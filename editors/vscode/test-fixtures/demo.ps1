# Hover each occurrence: types change from int to string at reassignment.
$number = 40 + 2
$number = "hello"
$number

# Automatic variables carry built-in type and documentation knowledge.
Join-Path $PSScriptRoot 'assets'
Test-Path (Join-Path $PSScriptRoot 'assets')
