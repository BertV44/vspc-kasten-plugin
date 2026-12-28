import fs from 'fs';
import path from 'path';
import { fileURLToPath } from 'url';
import { webpackBaseConfig } from '@veeam-vspc/configs';

const directory = path.dirname(fileURLToPath(import.meta.url));
const { version, config } = JSON.parse(fs.readFileSync(path.join(directory, 'package.json'), 'utf8'));
const shared = path.resolve(directory, 'node_modules/@veeam-vspc/shared');

export default webpackBaseConfig({
    entry: { main: ['./main'] },
    outputPath: 'build/ui-content',
    envVars: { VERSION: version, PUBLIC_URL: `/plugins/${config.pluginId}/`, PLUGIN_ID: config.pluginId },
    customRulesConfig: { scriptIncludePaths: [shared] },
    publicPath: { prod: '', dev: '/' },
    extraWebpackPluginOptions: {
        htmlWebpackPluginConfig: {
            favicon: path.resolve(directory, 'public/favicon.ico'),
            template: path.join(shared, 'public/index.html'),
        },
        cspPluginConfig: {
            directiveSet: {
                'default-src': [`'self'`],
                'connect-src': [`'self'`],
                'script-src': [`'self'`],
                'style-src': [`'self'`, `'unsafe-inline'`],
                'object-src': [`'none'`],
                'base-uri': [`'self'`],
                'img-src': [`'self'`, 'blob: data:'],
                'font-src': [`'self'`, 'data:'],
            },
        },
    },
});
