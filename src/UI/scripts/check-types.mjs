// The VSPC UI packages ship TypeScript sources that do not type-check without extra declarations.
// Report only the errors in this project's own files.
import { spawnSync } from 'node:child_process';

const result = spawnSync(process.execPath, ['node_modules/typescript/bin/tsc', '--noEmit', '--pretty', 'false'], {
    encoding: 'utf8',
});
if (result.error) throw result.error;

const lines = result.stdout.split('\n').filter(line => /error TS\d+/.test(line));
const own = lines.filter(line => !line.startsWith('node_modules/'));
if (result.status !== 0 && lines.length === 0) {
    console.error(result.stdout + result.stderr);
    process.exit(1);
}
console.log(`${own.length} type error(s) in project files, ${lines.length - own.length} ignored in SDK packages.`);
if (own.length > 0) {
    console.error(own.join('\n'));
    process.exit(1);
}
