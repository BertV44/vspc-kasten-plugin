import { describe, expect, test } from 'vitest';

import { errorMessage } from '../src/errors';
import { endpointPattern, looksLikePem, namespacePattern, tokenScopeChanged } from '../src/views/cluster-form';

describe('errorMessage', () => {
    test('reads the VSPC error body of the service', () => {
        expect(errorMessage({ errors: [{ message: 'Enter the token.', type: 'logical', code: 400 }] }, 'fallback')).toBe('Enter the token.');
    });

    test('skips empty messages and falls back', () => {
        expect(errorMessage({ errors: [{ message: '' }] }, 'fallback')).toBe('fallback');
        expect(errorMessage(undefined, 'fallback')).toBe('fallback');
        expect(errorMessage('text', 'fallback')).toBe('fallback');
    });

    test('reads a thrown Error', () => {
        expect(errorMessage(new Error('network'), 'fallback')).toBe('network');
    });
});

describe('cluster form checks', () => {
    test.each(['https://api.lab.example:6443', 'https://api.lab.example', 'https://10.0.0.1:6443/', 'HTTPS://API.LAB:6443'])(
        'accepts %s',
        endpoint => expect(endpointPattern.test(endpoint)).toBe(true),
    );

    test.each(['http://api.lab:6443', 'https://api.lab:6443/api', 'https://user@api.lab:6443', 'https://api.lab:6443?x=1', 'api.lab:6443', ''])(
        'refuses %s',
        endpoint => expect(endpointPattern.test(endpoint)).toBe(false),
    );

    test('namespace names', () => {
        expect(namespacePattern.test('kasten-io')).toBe(true);
        expect(namespacePattern.test('Kasten_IO')).toBe(false);
        expect(namespacePattern.test('-kasten')).toBe(false);
    });

    test('PEM', () => {
        expect(looksLikePem('-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----')).toBe(true);
        expect(looksLikePem('not a certificate')).toBe(false);
    });

    test('the token is asked again when the address or the CA changes', () => {
        const saved = { endpoint: 'https://api.lab:6443', caCertificatePem: 'CA' };
        expect(tokenScopeChanged(saved, { endpoint: 'https://api.lab:6443/', caCertificatePem: ' CA ' })).toBe(false);
        expect(tokenScopeChanged(saved, { endpoint: 'https://API.lab:6443', caCertificatePem: 'CA' })).toBe(false);
        expect(tokenScopeChanged(saved, { endpoint: 'https://other:6443', caCertificatePem: 'CA' })).toBe(true);
        expect(tokenScopeChanged(saved, { endpoint: 'https://api.lab:6443', caCertificatePem: 'OTHER' })).toBe(true);
        expect(tokenScopeChanged({ endpoint: 'https://api.lab:6443' }, { endpoint: 'https://api.lab:6443', caCertificatePem: '' })).toBe(false);
    });
});
