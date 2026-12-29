// @vitest-environment jsdom
import React from 'react';
import { cleanup, fireEvent, screen, waitFor } from '@testing-library/react';
import { defaultMaskPlaceholder } from '@veeam-vspc/shared/components';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { renderInShell } from './render';

const api = { getClusters: vi.fn(), create: vi.fn(), update: vi.fn() };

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

const save = (container: HTMLElement) => {
    const button = [...container.ownerDocument.querySelectorAll('button')].find(item => item.textContent?.trim() === 'SAVE');
    if (!button) {
        throw new Error('No Save button');
    }
    fireEvent.click(button);
};

describe('ClusterDialog', () => {
    const onClose = vi.fn();
    const onSaved = vi.fn();

    beforeEach(() => {
        vi.clearAllMocks();
        api.getClusters.mockResolvedValue([saved]);
        api.create.mockResolvedValue({ ...saved, id: 'c2' });
        api.update.mockResolvedValue(saved);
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
});
