import { describe, expect, test } from 'vitest';

import { errorMessage } from '../src/errors';
import { companyChoices, companyLabel, endpointPattern, looksLikePem, namespacePattern, tokenScopeChanged } from '../src/views/cluster-form';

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

describe('company choices', () => {
    const companies = [{ uid: 'a', name: 'Acme' }, { uid: 'b', name: 'Beta' }];
    const unknown = (uid: string) => `unknown ${uid}`;

    test('no company comes first, then the companies', () => {
        expect(companyChoices(companies, undefined, 'none', unknown)).toEqual([{ uid: '', name: 'none' }, ...companies]);
    });

    test('a linked company that is in the list is not added twice', () => {
        expect(companyChoices(companies, { uid: 'a', name: 'Acme' }, 'none', unknown)).toHaveLength(3);
    });

    test('a linked company that is not in the list stays selectable, with its name or marked unknown', () => {
        expect(companyChoices(companies, { uid: 'z', name: 'Zed' }, 'none', unknown)[1]).toEqual({ uid: 'z', name: 'Zed' });
        expect(companyChoices(companies, { uid: 'z' }, 'none', unknown)[1]).toEqual({ uid: 'z', name: 'unknown z' });
    });

    test('the label of a cluster', () => {
        expect(companyLabel({}, unknown)).toBe('');
        expect(companyLabel({ companyUid: 'a', companyName: 'Acme' }, unknown)).toBe('Acme');
        expect(companyLabel({ companyUid: 'z', companyUnknown: true }, unknown)).toBe('unknown z');
        expect(companyLabel({ companyUid: 'z' }, unknown)).toBe('z');
    });
});
