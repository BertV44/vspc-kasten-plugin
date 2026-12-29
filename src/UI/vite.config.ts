/// <reference types="vitest/config" />
import { readFileSync } from 'node:fs';
import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import csp from 'vite-plugin-csp-guard';
import { viteStaticCopy } from 'vite-plugin-static-copy';

const { version } = JSON.parse(readFileSync(new URL('./package.json', import.meta.url), 'utf8')) as { version: string };

export default defineConfig(({ mode }) => ({
    // VSPC serves the plugin under /plugins/{id}/, so production assets use relative URLs.
    base: mode === 'production' ? './' : '/',
    build: {
        // VspcPack packs this folder as ui-content (PluginUiContentDir in Service.csproj).
        outDir: 'build',
        assetsInlineLimit: () => false,
    },
    define: {
        'process.env.VERSION': JSON.stringify(version),
        // Empty on purpose: appMountPath then derives the mount from the URL the bundle was served from.
        'process.env.PUBLIC_URL': JSON.stringify(''),
    },
    plugins: [
        react(),
        // The portal loads texts from static/locales/predefined/<lang>/other.json below the plugin mount.
        viteStaticCopy({
            targets: [{ src: 'src/locales/**', dest: 'static/locales/predefined', rename: { stripBase: 2 } }],
        }),
        csp({
            build: { override: true },
            policy: {
                'default-src': ["'self'"],
                'connect-src': ["'self'"],
                'script-src': ["'self'"],
                'style-src': ["'self'", "'unsafe-inline'"],
                'object-src': ["'none'"],
                'base-uri': ["'self'"],
                'img-src': ["'self'", 'blob:', 'data:'],
                'font-src': ["'self'", 'data:'],
            },
        }),
    ],
    test: {
        // Plain tests run in node; a component test asks for jsdom in its first line.
        environment: 'node',
        include: ['test/**/*.test.ts', 'test/**/*.test.tsx'],
        setupFiles: ['test/setup.ts'],
        // waitFor may wait 5 s (test/setup.ts), and a test has several: the default 5 s test budget would cut a test short on a
        // busy machine before its own wait gives a clear error. A broken test still stops after 30 s.
        testTimeout: 30_000,
        // The UI kit ships ESM that imports CSS: Vitest has to transform it.
        server: { deps: { inline: ['@veeam', '@veeam-vspc'] } },
    },
}));
