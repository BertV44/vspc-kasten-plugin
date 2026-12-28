// Builds the VSPC plugin package: node packaging/build.mjs
// Signing: set VSPC_SIGN_CERT (path to a .p12) and VSPC_SIGN_PASSWORD. Without them the package is unsigned.
import { execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(fileURLToPath(import.meta.url), '..', '..');
const ui = join(root, 'src', 'UI');
const output = join(root, 'build');

const run = (command, args, options = {}) =>
    execFileSync(command, args, { stdio: 'inherit', cwd: root, shell: process.platform === 'win32', ...options });

if (!existsSync(join(root, 'sdk-drop', 'extracted', 'redist'))) {
    throw new Error('VSPC SDK 9.4 not found in sdk-drop/extracted. Download it from https://www.veeam.com/kb4311.');
}
if (process.platform !== 'win32') {
    // VspcPack packs the build output of the service as is. VSPC 9.4 on Windows needs the .exe launcher.
    console.warn('Not on Windows: the package has no VspcKastenPlugin.Service.exe and cannot run on a Windows VSPC server.');
}

rmSync(output, { recursive: true, force: true });

// npm 10 fails on the file: overrides of the UI kit ("Cannot read properties of null (reading 'edgesOut')").
run('npx', ['--yes', 'npm@11', 'ci', '--no-audit', '--no-fund'], { cwd: ui });
run('npm', ['run', 'build:production'], { cwd: ui });

// VspcPack runs the host once to export the REST specification. The host needs a writable data folder.
const dataRoot = mkdtempSync(join(tmpdir(), 'vspc-kasten-pack-'));
try {
    run('dotnet', ['build', join('src', 'Service'), '-t:VspcPack', '-c', 'Release', '--nologo'],
        { env: { ...process.env, VSPC_PLUGIN_DATA_ROOT: dataRoot } });
} finally {
    rmSync(dataRoot, { recursive: true, force: true });
}

const version = /<PluginVersion>([^<]+)<\/PluginVersion>/.exec(readFileSync(join(root, 'src', 'Service', 'Service.csproj'), 'utf8'))[1];
const nupkg = join(output, `VspcKastenPlugin.${version}.nupkg`);

const entries = listEntries(nupkg);
const forbidden = entries.filter(entry => /_communication\.|\.(p12|pfx|proto|key)$/i.test(entry));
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
