import { rm } from 'node:fs/promises';

await Promise.all([
    rm(new URL('../dist', import.meta.url), {
        recursive: true,
        force: true,
        maxRetries: 5,
        retryDelay: 100,
    }),
    rm(new URL('../server', import.meta.url), {
        recursive: true,
        force: true,
        maxRetries: 5,
        retryDelay: 100,
    }),
]);
