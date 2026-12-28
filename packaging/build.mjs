// Builds the VSPC plugin package: node packaging/build.mjs
// Signing: set VSPC_SIGN_CERT (path to a .p12) and VSPC_SIGN_PASSWORD. Without them the package is unsigned.
import { execFileSync } from 'node:child_process';
import { cpSync, existsSync, mkdirSync, readFileSync, readdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const ui = join(root, 'src', 'UI');
const output = join(root, 'build');
const staging = join(output, 'staging');
const content = join(staging, 'content', 'any', 'any');
const nuspec = 'VspcKastenPlugin.nuspec';

const run = (command, args, options = {}) =>
    execFileSync(command, args, { stdio: 'inherit', cwd: root, shell: process.platform === 'win32', ...options });

if (!existsSync(join(root, 'sdk-drop', 'extracted', 'npm_packages'))) {
    throw new Error('VSPC SDK not found in sdk-drop/extracted. Download it from https://www.veeam.com/kb4311.');
}

rmSync(output, { recursive: true, force: true });
mkdirSync(content, { recursive: true });

run('npm', ['ci', '--no-audit', '--no-fund'], { cwd: ui });
run('npm', ['run', 'build'], { cwd: ui });

run('dotnet', ['publish', join('src', 'Service'), '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
    '-o', join(content, 'service'), '--nologo']);

cpSync(join(ui, 'build', 'ui-content'), join(content, 'ui-content'), { recursive: true });
cpSync(join(ui, 'public', 'favicon.png'), join(content, 'ui-content', 'favicon.png'));
mkdirSync(join(content, 'ui-layout-config'));
cpSync(join(ui, 'public', 'page-config.json'), join(content, 'ui-layout-config', 'page-config.json'));
mkdirSync(join(content, 'rest-specification'));
cpSync(join(root, 'packaging', 'api.json'), join(content, 'rest-specification', 'api.json'));
cpSync(join(root, 'packaging', 'plugin.manifest.xml'), join(content, 'plugin.manifest.xml'));
cpSync(join(root, 'packaging', nuspec), join(staging, nuspec));

const forbidden = readdirSync(staging, { recursive: true })
    .filter(file => /_communication\.|\.(p12|pfx|proto|key)$/i.test(file));
if (forbidden.length) {
    throw new Error(`Refusing to package: ${forbidden.join(', ')}`);
}

const project = join(output, 'pack', 'pack.csproj');
mkdirSync(dirname(project));
writeFileSync(project, `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
    <NoWarn>NU5128;NU5100</NoWarn>
  </PropertyGroup>
</Project>
`);
run('dotnet', ['pack', project, '-o', output, '--nologo',
    `-p:NuspecFile=${join(staging, nuspec)}`, `-p:NuspecBasePath=${staging}`]);

const version = /<version>([^<]+)<\/version>/.exec(readFileSync(join(staging, nuspec), 'utf8'))[1];
const nupkg = join(output, `VspcKastenPlugin.${version}.nupkg`);
const { VSPC_SIGN_CERT: certificate, VSPC_SIGN_PASSWORD: password, VSPC_SIGN_TIMESTAMPER: timestamper } = process.env;
if (certificate) {
    run('dotnet', ['nuget', 'sign', nupkg, '--certificate-path', certificate, '--certificate-password', password ?? '',
        ...(timestamper ? ['--timestamper', timestamper] : []), '--overwrite']);
    // "dotnet nuget verify" rejects self-signed certificates, so only the presence of the signature is checked.
    if (!readFileSync(nupkg).includes('.signature.p7s')) {
        throw new Error('The package has no signature.');
    }
} else {
    console.warn('UNSIGNED package: VSPC requires a signed package.');
}
console.log(`Package: ${nupkg}`);
