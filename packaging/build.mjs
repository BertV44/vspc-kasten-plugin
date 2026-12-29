// Builds the VSPC plugin package: node packaging/build.mjs
// Signing: set VSPC_SIGN_CERT (path to a .p12) and VSPC_SIGN_PASSWORD. Without them the package is unsigned.
import { execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { inflateRawSync } from 'node:zlib';

const root = join(fileURLToPath(import.meta.url), '..', '..');
const ui = join(root, 'src', 'UI');
const output = join(root, 'build');

const run = (command, args, options = {}) =>
    execFileSync(command, args, { stdio: 'inherit', cwd: root, shell: process.platform === 'win32', ...options });

if (!existsSync(join(root, 'sdk-drop', 'extracted', 'redist'))) {
    throw new Error('VSPC SDK 9.4 not found in sdk-drop/extracted. Download it from https://www.veeam.com/kb4311.');
}

rmSync(output, { recursive: true, force: true });

// The SDK writes src/Service/plugin.manifest.xml only when it is missing, so a stale copy would go into the package
// without the entries of a newer Service.csproj (PluginSupportsConfigurationBackup, for example). Git ignores it.
rmSync(join(root, 'src', 'Service', 'plugin.manifest.xml'), { force: true });

// npm 10 fails on the file: overrides of the UI kit ("Cannot read properties of null (reading 'edgesOut')").
run('npx', ['--yes', 'npm@11', 'ci', '--no-audit', '--no-fund'], { cwd: ui });
run('npm', ['run', 'build:production'], { cwd: ui });

// VspcPack packs the build output of the service as is, and VSPC 9.4 on Windows starts
// VspcKastenPlugin.Service.exe. On Windows one build does both. Elsewhere the build runs twice: a build
// for the local OS exports the REST specification (the export runs the host, which cannot run a win-x64
// build here), then a win-x64 build packs the Windows launcher with that specification.
// The host needs a writable data folder for the export.
const dataRoot = mkdtempSync(join(tmpdir(), 'vspc-kasten-pack-'));
const env = { env: { ...process.env, VSPC_PLUGIN_DATA_ROOT: dataRoot } };
try {
    if (process.platform === 'win32') {
        run('dotnet', ['build', join('src', 'Service'), '-t:VspcPack', '-c', 'Release', '--nologo'], env);
    } else {
        const specification = join(dataRoot, 'api.json');
        run('dotnet', ['build', join('src', 'Service'), '-c', 'Release', '--nologo', `-p:PluginRestSpecPath=${specification}`], env);
        if (!existsSync(specification)) {
            throw new Error('The REST specification was not exported.');
        }
        run('dotnet', ['build', join('src', 'Service'), '-t:VspcPack', '-c', 'Release', '--nologo',
            '-r', 'win-x64', '--self-contained', 'false',
            '-p:SkipPluginRestSpecExport=true', `-p:PluginRestSpecPath=${specification}`], env);
    }
} finally {
    rmSync(dataRoot, { recursive: true, force: true });
}

const version = /<PluginVersion>([^<]+)<\/PluginVersion>/.exec(readFileSync(join(root, 'src', 'Service', 'Service.csproj'), 'utf8'))[1];
const nupkg = join(output, `VspcKastenPlugin.${version}.nupkg`);

const entries = listEntries(nupkg);

// VSPC forwards a browser call to the service when its path contains a path of the REST specification,
// so the specification must hold the plugin's own routes only (docs/sdk-deviations.md, item 19).
const specification = JSON.parse(readEntry(nupkg, 'content/any/any/rest-specification/api.json'));
const unexpected = Object.keys(specification.paths ?? {})
    .filter(path => !path.startsWith('/api/v1/kasten/') && path !== '/static/locales/{origin}/{lang}/other.json');
if (unexpected.length) {
    throw new Error(`Refusing the package: unexpected paths in api.json: ${unexpected.join(', ')}`);
}
const forbidden = entries.filter(entry => /_communication\.|\.(p12|pfx|proto|key)$/i.test(entry));
if (!entries.includes('content/any/any/service/VspcKastenPlugin.Service.exe')) {
    throw new Error('Refusing the package: the Windows launcher VspcKastenPlugin.Service.exe is missing.');
}
if (forbidden.length) {
    throw new Error(`Refusing the package: ${forbidden.join(', ')}`);
}

const { VSPC_SIGN_CERT: certificate, VSPC_SIGN_PASSWORD: password, VSPC_SIGN_TIMESTAMPER: timestamper } = process.env;
if (certificate) {
    run('dotnet', ['nuget', 'sign', nupkg, '--certificate-path', certificate, '--certificate-password', password ?? '',
        ...(timestamper ? ['--timestamper', timestamper] : []), '--overwrite']);
    // "dotnet nuget verify" rejects self-signed certificates, so only the presence of the signature is checked.
    if (!readFileSync(nupkg).includes('.signature.p7s')) {
        throw new Error('The package has no signature.');
    }
} else {
    console.warn('UNSIGNED package: VSPC refuses unsigned packages by default.');
}
console.log(`Package: ${nupkg} (${entries.length} entries)`);

/** The text of one stored or deflated entry of a zip file. */
function readEntry(file, name) {
    const zip = readFileSync(file);
    let offset = zip.lastIndexOf(Buffer.from([0x50, 0x4b, 0x05, 0x06]));
    const count = zip.readUInt16LE(offset + 10);
    offset = zip.readUInt32LE(offset + 16);
    for (let i = 0; i < count; i++) {
        const method = zip.readUInt16LE(offset + 10);
        const size = zip.readUInt32LE(offset + 20);
        const nameLength = zip.readUInt16LE(offset + 28);
        const extraLength = zip.readUInt16LE(offset + 30);
        const commentLength = zip.readUInt16LE(offset + 32);
        const local = zip.readUInt32LE(offset + 42);
        if (zip.toString('utf8', offset + 46, offset + 46 + nameLength) === name) {
            const start = local + 30 + zip.readUInt16LE(local + 26) + zip.readUInt16LE(local + 28);
            const data = zip.subarray(start, start + size);
            return (method === 8 ? inflateRawSync(data) : data).toString('utf8');
        }
        offset += 46 + nameLength + extraLength + commentLength;
    }
    throw new Error(`${name} is missing from the package.`);
}

/** Entry names of a zip file, read from its central directory. */
function listEntries(file) {
    const zip = readFileSync(file);
    const end = zip.lastIndexOf(Buffer.from([0x50, 0x4b, 0x05, 0x06]));
    const count = zip.readUInt16LE(end + 10);
    let offset = zip.readUInt32LE(end + 16);
    const names = [];
    for (let i = 0; i < count; i++) {
        const nameLength = zip.readUInt16LE(offset + 28);
        const extraLength = zip.readUInt16LE(offset + 30);
        const commentLength = zip.readUInt16LE(offset + 32);
        names.push(zip.toString('utf8', offset + 46, offset + 46 + nameLength));
        offset += 46 + nameLength + extraLength + commentLength;
    }
    return names;
}
