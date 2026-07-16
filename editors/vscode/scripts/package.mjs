import { readFile, readdir, writeFile } from 'node:fs/promises';
import { extname, join, relative, resolve, sep } from 'node:path';
import { deflateRawSync } from 'node:zlib';

const root = resolve(import.meta.dirname, '..');
const serverDirectory = process.env.PWR_SERVER_DIRECTORY
    ? resolve(process.env.PWR_SERVER_DIRECTORY)
    : join(root, 'server');
const manifest = JSON.parse(await readFile(join(root, 'package.json'), 'utf8'));
const outputName = `${manifest.name}-${manifest.version}.vsix`;
const crcTable = new Uint32Array(256);
for (let index = 0; index < crcTable.length; index++) {
    let value = index;
    for (let bit = 0; bit < 8; bit++) {
        value = (value & 1) !== 0 ? 0xedb88320 ^ (value >>> 1) : value >>> 1;
    }
    crcTable[index] = value >>> 0;
}

const files = [
    virtualFile('[Content_Types].xml', createContentTypes()),
    virtualFile('extension.vsixmanifest', createVsixManifest(manifest)),
    diskFile('extension/LICENSE.txt', join(root, 'LICENSE')),
    diskFile('extension/language-configuration.json', join(root, 'language-configuration.json')),
    diskFile('extension/package.json', join(root, 'package.json')),
    diskFile('extension/readme.md', join(root, 'README.md')),
];

await addDirectory(files, join(root, 'dist'), 'extension/dist', file => extname(file) !== '.map');
await addDirectory(files, serverDirectory, 'extension/server');
await addDirectory(files, join(root, 'syntaxes'), 'extension/syntaxes');

const archive = createZip(await Promise.all(files.map(async file => ({
    name: file.name,
    data: file.data ?? await readFile(file.path),
}))));
await writeFile(join(root, outputName), archive);
console.log(`Packaged ${outputName} (${files.length} files, ${archive.length} bytes)`);

function diskFile(name, path) {
    return { name, path };
}

function virtualFile(name, text) {
    return { name, data: Buffer.from(text, 'utf8') };
}

async function addDirectory(target, directory, archiveDirectory, predicate = () => true) {
    const entries = await readdir(directory, { withFileTypes: true });
    for (const entry of entries) {
        const path = join(directory, entry.name);
        if (entry.isDirectory()) {
            await addDirectory(target, path, `${archiveDirectory}/${entry.name}`, predicate);
        } else if (entry.isFile() && predicate(path)) {
            target.push(diskFile(
                `${archiveDirectory}/${relative(directory, path).split(sep).join('/')}`,
                path));
        }
    }
}

function createVsixManifest(packageManifest) {
    const tags = [...packageManifest.keywords, 'PWR', '__ext_pwr', 'PowerShell', '__ext_ps1', '__ext_psm1', '__ext_psd1'];
    return `<?xml version="1.0" encoding="utf-8"?>
<PackageManifest Version="2.0.0" xmlns="http://schemas.microsoft.com/developer/vsx-schema/2011">
  <Metadata>
    <Identity Language="en-US" Id="${xml(packageManifest.name)}" Version="${xml(packageManifest.version)}" Publisher="${xml(packageManifest.publisher)}" />
    <DisplayName>${xml(packageManifest.displayName)}</DisplayName>
    <Description xml:space="preserve">${xml(packageManifest.description)}</Description>
    <Tags>${tags.map(xml).join(',')}</Tags>
    <Categories>${packageManifest.categories.map(xml).join(',')}</Categories>
    <GalleryFlags>Public</GalleryFlags>
    <Properties>
      <Property Id="Microsoft.VisualStudio.Code.Engine" Value="${xml(packageManifest.engines.vscode)}" />
      <Property Id="Microsoft.VisualStudio.Code.ExtensionKind" Value="workspace" />
      <Property Id="Microsoft.VisualStudio.Code.ExecutesCode" Value="true" />
      <Property Id="Microsoft.VisualStudio.Services.GitHubFlavoredMarkdown" Value="true" />
      <Property Id="Microsoft.VisualStudio.Services.Content.Pricing" Value="Free" />
    </Properties>
    <License>extension/LICENSE.txt</License>
  </Metadata>
  <Installation><InstallationTarget Id="Microsoft.VisualStudio.Code" /></Installation>
  <Dependencies />
  <Assets>
    <Asset Type="Microsoft.VisualStudio.Code.Manifest" Path="extension/package.json" Addressable="true" />
    <Asset Type="Microsoft.VisualStudio.Services.Content.Details" Path="extension/readme.md" Addressable="true" />
    <Asset Type="Microsoft.VisualStudio.Services.Content.License" Path="extension/LICENSE.txt" Addressable="true" />
  </Assets>
</PackageManifest>`;
}

function createContentTypes() {
    return `<?xml version="1.0" encoding="utf-8"?>
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
  <Default Extension="dll" ContentType="application/octet-stream" />
  <Default Extension="exe" ContentType="application/octet-stream" />
  <Default Extension="js" ContentType="application/javascript" />
  <Default Extension="json" ContentType="application/json" />
  <Default Extension="md" ContentType="text/markdown" />
  <Default Extension="pdb" ContentType="application/octet-stream" />
  <Default Extension="txt" ContentType="text/plain" />
  <Default Extension="vsixmanifest" ContentType="text/xml" />
</Types>`;
}

function xml(value) {
    return String(value)
        .replaceAll('&', '&amp;')
        .replaceAll('<', '&lt;')
        .replaceAll('>', '&gt;')
        .replaceAll('"', '&quot;')
        .replaceAll("'", '&apos;');
}

function createZip(entries) {
    const localParts = [];
    const centralParts = [];
    let offset = 0;
    const now = new Date();
    const time = (now.getHours() << 11) | (now.getMinutes() << 5) | (now.getSeconds() >> 1);
    const date = ((now.getFullYear() - 1980) << 9) | ((now.getMonth() + 1) << 5) | now.getDate();

    for (const entry of entries) {
        const name = Buffer.from(entry.name, 'utf8');
        const compressed = deflateRawSync(entry.data, { level: 9 });
        const checksum = crc32(entry.data);
        const local = Buffer.alloc(30);
        local.writeUInt32LE(0x04034b50, 0);
        local.writeUInt16LE(20, 4);
        local.writeUInt16LE(0x0800, 6);
        local.writeUInt16LE(8, 8);
        local.writeUInt16LE(time, 10);
        local.writeUInt16LE(date, 12);
        local.writeUInt32LE(checksum, 14);
        local.writeUInt32LE(compressed.length, 18);
        local.writeUInt32LE(entry.data.length, 22);
        local.writeUInt16LE(name.length, 26);
        localParts.push(local, name, compressed);

        const central = Buffer.alloc(46);
        central.writeUInt32LE(0x02014b50, 0);
        central.writeUInt16LE(20, 4);
        central.writeUInt16LE(20, 6);
        central.writeUInt16LE(0x0800, 8);
        central.writeUInt16LE(8, 10);
        central.writeUInt16LE(time, 12);
        central.writeUInt16LE(date, 14);
        central.writeUInt32LE(checksum, 16);
        central.writeUInt32LE(compressed.length, 20);
        central.writeUInt32LE(entry.data.length, 24);
        central.writeUInt16LE(name.length, 28);
        central.writeUInt32LE(offset, 42);
        centralParts.push(central, name);
        offset += local.length + name.length + compressed.length;
    }

    const centralDirectory = Buffer.concat(centralParts);
    const end = Buffer.alloc(22);
    end.writeUInt32LE(0x06054b50, 0);
    end.writeUInt16LE(entries.length, 8);
    end.writeUInt16LE(entries.length, 10);
    end.writeUInt32LE(centralDirectory.length, 12);
    end.writeUInt32LE(offset, 16);
    return Buffer.concat([...localParts, centralDirectory, end]);
}

function crc32(data) {
    let crc = 0xffffffff;
    for (const value of data) {
        crc = crcTable[(crc ^ value) & 0xff] ^ (crc >>> 8);
    }
    return (crc ^ 0xffffffff) >>> 0;
}
