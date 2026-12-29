// @vitest-environment jsdom
import React from 'react';
import { cleanup, fireEvent, screen, waitFor } from '@testing-library/react';
import { defaultMaskPlaceholder } from '@veeam-vspc/shared/components';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { renderInShell } from './render';

const api = { getClusters: vi.fn(), getCompanies: vi.fn(), create: vi.fn(), update: vi.fn(), testCluster: vi.fn() };

// A stable t, as react-i18next gives (a new one on every render would rerun every effect that uses it).
// Built in vi.hoisted: importing ./render from the factory would deadlock, since the UI kit imports react-i18next.
const translation = vi.hoisted(() => {
    const texts = new Proxy({}, { get: (_, key) => String(key) }) as Record<string, string>;
    return { t: (selector: (lang: Record<string, string>) => string) => selector(texts) };
});
vi.mock('react-i18next', () => ({ useTranslation: () => translation }));
vi.mock('../src/api', async () => ({ ...(await vi.importActual<typeof import('../src/api')>('../src/api')), useKastenApi: () => api }));

const { ClusterDialog } = await import('../src/views/ClusterDialog');

const saved = {
    id: 'c1',
    name: 'prod-paris',
    endpoint: 'https://api.prod-paris.example:6443',
    kastenNamespace: 'kasten-io',
    hasCaCertificate: true,
    caCertificatePem: '-----BEGIN CERTIFICATE-----\nMIIB\n-----END CERTIFICATE-----',
    token: { state: 'Valid', fromClaim: true },
};

// The kit's inputs carry no name attribute: a field is found by its label, as a user finds it.
const labels: Record<string, RegExp> = {
    name: /^FIELD_NAME:/,
    endpoint: /^FIELD_ENDPOINT:/,
    kastenNamespace: /^FIELD_NAMESPACE:/,
    token: /^FIELD_TOKEN:/,
    caCertificatePem: /^FIELD_CA:/,
};

const input = (_container: HTMLElement, name: string) => screen.getByLabelText<HTMLInputElement | HTMLTextAreaElement>(labels[name]);

const type = (container: HTMLElement, name: string, value: string) => {
    const element = input(container, name);
    fireEvent.focus(element);
    fireEvent.change(element, { target: { value } });
    fireEvent.blur(element);
};

const press = (container: HTMLElement, text: string) => {
    const button = [...container.ownerDocument.querySelectorAll('button')].find(item => item.textContent?.trim() === text);
    if (!button) {
        throw new Error(`No ${text} button`);
    }
    fireEvent.click(button);
};

const buttonOf = (container: HTMLElement, text: string) => {
    const button = [...container.ownerDocument.querySelectorAll('button')].find(item => item.textContent?.trim() === text);
    if (!button) {
        throw new Error(`No ${text} button`);
    }
    return button;
};

const save = (container: HTMLElement) => press(container, 'SAVE');
const test = (container: HTMLElement) => press(container, 'TEST');

describe('ClusterDialog', () => {
    const onClose = vi.fn();
    const onSaved = vi.fn();

    beforeEach(() => {
        vi.clearAllMocks();
        api.getClusters.mockResolvedValue([saved]);
        api.getCompanies.mockResolvedValue({ items: [{ uid: 'co-1', name: 'Acme' }, { uid: 'co-2', name: 'Beta' }], truncated: false });
        api.create.mockResolvedValue({ ...saved, id: 'c2' });
        api.update.mockResolvedValue(saved);
        api.testCluster.mockResolvedValue({ succeeded: true, message: 'Read the Kasten policies.' });
    });

    afterEach(cleanup);

    it('adds a cluster with the token the user typed', async () => {
        const view = renderInShell(<ClusterDialog onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => input(view.container, 'name'));

        type(view.container, 'name', ' prod-lyon ');
        type(view.container, 'endpoint', 'https://api.prod-lyon.example:6443');
        type(view.container, 'token', 'eyJhbGciOiJSUzI1NiJ9.e30.c2ln');
        save(view.container);

        await waitFor(() => expect(api.create).toHaveBeenCalled());
        expect(api.create).toHaveBeenCalledWith({
            name: 'prod-lyon',
            endpoint: 'https://api.prod-lyon.example:6443',
            kastenNamespace: 'kasten-io',
            caCertificatePem: '',
            companyUid: null,
            token: 'eyJhbGciOiJSUzI1NiJ9.e30.c2ln',
        });
        await waitFor(() => expect(onSaved).toHaveBeenCalled());
        expect(onClose).toHaveBeenCalled();
    });

    it('does not save an address that is not https', async () => {
        const view = renderInShell(<ClusterDialog onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => input(view.container, 'name'));

        type(view.container, 'name', 'plain');
        type(view.container, 'endpoint', 'http://api.plain.example:6443');
        type(view.container, 'token', 'token');
        save(view.container);

        await new Promise(resolve => setTimeout(resolve, 50));
        expect(api.create).not.toHaveBeenCalled();
    });

    it('keeps the saved token when the user does not type one', async () => {
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));
        expect(input(view.container, 'token').value).not.toBe('eyJ');

        type(view.container, 'name', 'prod-paris-2');
        save(view.container);

        await waitFor(() => expect(api.update).toHaveBeenCalled());
        const [id, body] = api.update.mock.calls[0];
        expect(id).toBe('c1');
        expect(body).toEqual({
            name: 'prod-paris-2',
            endpoint: saved.endpoint,
            kastenNamespace: 'kasten-io',
            caCertificatePem: saved.caCertificatePem,
            companyUid: null,
        });
        expect(body).not.toHaveProperty('token');
        expect(JSON.stringify(body)).not.toContain(defaultMaskPlaceholder);
    });

    it('asks for the token again when the address changes', async () => {
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));

        type(view.container, 'endpoint', 'https://other.example:6443');
        save(view.container);
        await new Promise(resolve => setTimeout(resolve, 50));
        expect(api.update).not.toHaveBeenCalled();

        // With the token typed again, the change goes out, the new token with it.
        type(view.container, 'token', 'new-token');
        save(view.container);
        await waitFor(() => expect(api.update).toHaveBeenCalled());
        expect(api.update.mock.calls[0][1]).toMatchObject({ endpoint: 'https://other.example:6443', token: 'new-token' });
    });

    // A cluster restored from a configuration backup has no token: the field is empty and required, never the mask.
    it('asks for a token for a cluster that has none, and sends it', async () => {
        api.getClusters.mockResolvedValue([{ ...saved, token: { state: 'Missing', fromClaim: false } }]);
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));
        expect(input(view.container, 'token').value).toBe('');
        expect(view.getAllByText('TOKEN_MISSING_HINT').length).toBeGreaterThan(0);

        save(view.container);
        await new Promise(resolve => setTimeout(resolve, 50));
        expect(api.update).not.toHaveBeenCalled();

        type(view.container, 'token', 'restored-token');
        save(view.container);
        await waitFor(() => expect(api.update).toHaveBeenCalled());
        expect(api.update.mock.calls[0][1]).toMatchObject({ token: 'restored-token' });
    });

    it('shows the reason the service gives', async () => {
        api.create.mockRejectedValue({ errors: [{ message: 'Another cluster on this host has a different CA.', type: 'logical', code: 400 }] });
        const view = renderInShell(<ClusterDialog onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => input(view.container, 'name'));

        type(view.container, 'name', 'dup');
        type(view.container, 'endpoint', 'https://api.dup.example:6443');
        type(view.container, 'token', 'token');
        save(view.container);

        await waitFor(() => expect(view.getByText('Another cluster on this host has a different CA.')).toBeInTheDocument());
        expect(onSaved).not.toHaveBeenCalled();
    });

    it('tests the form as it is, with the token typed, and saves nothing', async () => {
        const view = renderInShell(<ClusterDialog onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => input(view.container, 'name'));

        type(view.container, 'name', 'try-out');
        type(view.container, 'endpoint', 'https://api.try-out.example:6443');
        type(view.container, 'token', 'typed-token');
        test(view.container);

        await waitFor(() => expect(api.testCluster).toHaveBeenCalled());
        expect(api.testCluster).toHaveBeenCalledWith({
            name: 'try-out',
            endpoint: 'https://api.try-out.example:6443',
            kastenNamespace: 'kasten-io',
            caCertificatePem: '',
            token: 'typed-token',
        });
        await waitFor(() => expect(view.getByText('TEST_SUCCEEDED')).toBeInTheDocument());
        expect(api.create).not.toHaveBeenCalled();
        expect(onSaved).not.toHaveBeenCalled();
        expect(onClose).not.toHaveBeenCalled();
    });

    it('does not test an invalid form', async () => {
        const view = renderInShell(<ClusterDialog onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => input(view.container, 'name'));

        type(view.container, 'name', 'plain');
        type(view.container, 'endpoint', 'http://api.plain.example:6443');
        type(view.container, 'token', 'token');
        test(view.container);

        await new Promise(resolve => setTimeout(resolve, 50));
        expect(api.testCluster).not.toHaveBeenCalled();
    });

    it('tests a saved cluster by its id, without the mask as a token', async () => {
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));

        test(view.container);

        await waitFor(() => expect(api.testCluster).toHaveBeenCalled());
        const [body] = api.testCluster.mock.calls[0];
        expect(body).toMatchObject({ id: 'c1', endpoint: saved.endpoint });
        expect(body).not.toHaveProperty('token');
        expect(JSON.stringify(body)).not.toContain(defaultMaskPlaceholder);
    });

    // The buttons are disabled while a request is in flight, and a click on one then starts nothing: no double save, no second test.
    it.each([
        ['a test', 'test'],
        ['a save', 'save'],
    ] as const)('disables Save and Test while %s is in flight', async (_label, running) => {
        let finish!: (result?: unknown) => void;
        const pending = new Promise(resolve => {
            finish = resolve;
        });
        api.testCluster.mockReturnValue(pending);
        api.update.mockReturnValue(pending);
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));
        expect(buttonOf(view.container, 'SAVE')).not.toHaveAttribute('aria-disabled');
        expect(buttonOf(view.container, 'TEST')).not.toHaveAttribute('aria-disabled');

        (running === 'test' ? test : save)(view.container);

        // The kit marks a disabled button with aria-disabled, not the disabled attribute.
        await waitFor(() => expect(buttonOf(view.container, 'SAVE')).toHaveAttribute('aria-disabled', 'true'));
        expect(buttonOf(view.container, 'TEST')).toHaveAttribute('aria-disabled', 'true');
        save(view.container);
        test(view.container);
        await new Promise(resolve => setTimeout(resolve, 50));
        expect(api.testCluster).toHaveBeenCalledTimes(running === 'test' ? 1 : 0);
        expect(api.update).toHaveBeenCalledTimes(running === 'save' ? 1 : 0);

        finish({ succeeded: true, message: '' });

        if (running === 'test') {
            await waitFor(() => expect(buttonOf(view.container, 'SAVE')).not.toHaveAttribute('aria-disabled'));
            expect(buttonOf(view.container, 'TEST')).not.toHaveAttribute('aria-disabled');
        } else {
            await waitFor(() => expect(onSaved).toHaveBeenCalledTimes(1));
        }
    });

    it('shows why a test failed', async () => {
        api.testCluster.mockResolvedValue({
            succeeded: false,
            message: 'The cluster rejected the token.',
            error: { kind: 'TokenRejected', httpStatus: 401 },
        });
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));

        test(view.container);

        await waitFor(() => expect(view.getByText(/TEST_FAILED READ_ERROR_TOKEN_REJECTED \(HTTP 401\)/)).toBeInTheDocument());
        expect(view.queryByText('TEST_SUCCEEDED')).not.toBeInTheDocument();
    });

    it('shows the refusal of the service when the form cannot be tested', async () => {
        api.testCluster.mockRejectedValue({ errors: [{ message: 'The address or the CA changed: enter the token again.', type: 'logical', code: 400 }] });
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));

        test(view.container);

        await waitFor(() => expect(view.getByText('The address or the CA changed: enter the token again.')).toBeInTheDocument());
    });

    it('forgets the result of a test when the form changes', async () => {
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));
        test(view.container);
        await waitFor(() => expect(view.getByText('TEST_SUCCEEDED')).toBeInTheDocument());

        type(view.container, 'name', 'prod-paris-2');

        await waitFor(() => expect(view.queryByText('TEST_SUCCEEDED')).not.toBeInTheDocument());
    });

    it('asks the service for the companies and shows the Company field', async () => {
        const view = renderInShell(<ClusterDialog onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => input(view.container, 'name'));

        await waitFor(() => expect(api.getCompanies).toHaveBeenCalledTimes(1));
        expect(screen.getByLabelText(/^FIELD_COMPANY:/)).toBeInTheDocument();
        expect(view.queryByText('COMPANIES_LOAD_FAILED')).not.toBeInTheDocument();
    });

    it('keeps the saved company link when the user does not touch it, even when the list does not hold it', async () => {
        api.getClusters.mockResolvedValue([{ ...saved, companyUid: 'co-gone', companyUnknown: true }]);
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));
        await waitFor(() => expect(api.getCompanies).toHaveBeenCalled());

        type(view.container, 'name', 'prod-paris-2');
        save(view.container);

        await waitFor(() => expect(api.update).toHaveBeenCalled());
        expect(api.update.mock.calls[0][1]).toMatchObject({ name: 'prod-paris-2', companyUid: 'co-gone' });
    });

    it('does not send the company with a connection test', async () => {
        api.getClusters.mockResolvedValue([{ ...saved, companyUid: 'co-1', companyName: 'Acme' }]);
        const view = renderInShell(<ClusterDialog clusterId='c1' onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => expect(input(view.container, 'name').value).toBe('prod-paris'));

        test(view.container);

        await waitFor(() => expect(api.testCluster).toHaveBeenCalled());
        expect(api.testCluster.mock.calls[0][0]).not.toHaveProperty('companyUid');
    });

    it('still saves when the list of companies cannot be loaded, and says so', async () => {
        api.getCompanies.mockRejectedValue(new Error('VSPC did not answer'));
        const view = renderInShell(<ClusterDialog onClose={onClose} onSaved={onSaved} />);
        await waitFor(() => input(view.container, 'name'));
        await waitFor(() => expect(view.getByText('COMPANIES_LOAD_FAILED')).toBeInTheDocument());

        type(view.container, 'name', 'no-list');
        type(view.container, 'endpoint', 'https://api.no-list.example:6443');
        type(view.container, 'token', 'token');
        save(view.container);

        await waitFor(() => expect(api.create).toHaveBeenCalled());
        expect(api.create.mock.calls[0][0]).toMatchObject({ name: 'no-list', companyUid: null });
    });
});
