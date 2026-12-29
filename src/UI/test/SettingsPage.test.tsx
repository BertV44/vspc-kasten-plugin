// @vitest-environment jsdom
import React from 'react';
import { cleanup, fireEvent, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { renderInShell } from './render';

const api = { getSettings: vi.fn(), saveSettings: vi.fn() };

// A stable t, as react-i18next gives. Built in vi.hoisted: importing ./render from the factory would deadlock.
const translation = vi.hoisted(() => {
    const texts = new Proxy({}, { get: (_, key) => String(key) }) as Record<string, string>;
    return { t: (selector: (lang: Record<string, string>) => string) => selector(texts) };
});
vi.mock('react-i18next', () => ({ useTranslation: () => translation }));
vi.mock('../src/api', async () => ({ ...(await vi.importActual<typeof import('../src/api')>('../src/api')), useKastenApi: () => api }));

const { SettingsPage } = await import('../src/views/SettingsPage');

const settings = (features = { perPolicyAlarms: false, billing: false }) => ({
    summaryEmailEnabled: false,
    summaryEmailOnlyWithProblems: true,
    perPolicyAlarmsEnabled: false,
    billingEnabled: false,
    features,
});

const press = (container: HTMLElement, text: string) => {
    const button = [...container.ownerDocument.querySelectorAll('button')].find(item => item.textContent?.trim() === text);
    if (!button) {
        throw new Error(`No ${text} button`);
    }
    fireEvent.click(button);
};

describe('SettingsPage', () => {
    beforeEach(() => {
        vi.clearAllMocks();
        api.getSettings.mockResolvedValue(settings());
        api.saveSettings.mockImplementation(async input => ({ ...settings(), ...input }));
    });

    afterEach(cleanup);

    it('shows the e-mail settings and hides the features the service does not offer', async () => {
        const view = renderInShell(<SettingsPage />);

        await waitFor(() => expect(view.getAllByText('SUMMARY_EMAIL_ENABLED').length).toBeGreaterThan(0));
        expect(view.getAllByText('SUMMARY_EMAIL_ONLY_PROBLEMS_HELP').length).toBeGreaterThan(0);
        expect(view.queryByText('PER_POLICY_ALARMS_ENABLED')).not.toBeInTheDocument();
        expect(view.queryByText('BILLING_ENABLED')).not.toBeInTheDocument();
    });

    it('shows a feature once the service offers it', async () => {
        api.getSettings.mockResolvedValue(settings({ perPolicyAlarms: true, billing: true }));
        const view = renderInShell(<SettingsPage />);

        await waitFor(() => expect(view.getAllByText('PER_POLICY_ALARMS_ENABLED').length).toBeGreaterThan(0));
        expect(view.getAllByText('BILLING_ENABLED').length).toBeGreaterThan(0);
    });

    it('lets the Portal Administrator turn the e-mail on and save, sending only the settings that are shown', async () => {
        const view = renderInShell(<SettingsPage />);
        await waitFor(() => expect(view.getAllByText('SUMMARY_EMAIL_ENABLED').length).toBeGreaterThan(0));

        fireEvent.click(view.getByRole('switch', { name: 'SUMMARY_EMAIL_ENABLED' }));
        press(view.container, 'SAVE');

        await waitFor(() => expect(api.saveSettings).toHaveBeenCalled());
        expect(api.saveSettings).toHaveBeenCalledWith({ summaryEmailEnabled: true, summaryEmailOnlyWithProblems: true });
        await waitFor(() => expect(view.getAllByText('SETTINGS_SAVED').length).toBeGreaterThan(0));
    });

    it('sends the billing setting once the service offers it, and shows its help', async () => {
        api.getSettings.mockResolvedValue(settings({ perPolicyAlarms: true, billing: true }));
        const view = renderInShell(<SettingsPage />);
        await waitFor(() => expect(view.getAllByText('BILLING_ENABLED').length).toBeGreaterThan(0));
        expect(view.getAllByText('BILLING_HELP').length).toBeGreaterThan(0);

        fireEvent.click(view.getByRole('switch', { name: 'BILLING_ENABLED' }));
        press(view.container, 'SAVE');

        await waitFor(() => expect(api.saveSettings).toHaveBeenCalled());
        expect(api.saveSettings).toHaveBeenCalledWith(expect.objectContaining({ billingEnabled: true }));
    });

    it('shows the Portal Operator the settings read-only, with no Save', async () => {
        const view = renderInShell(<SettingsPage />, { administrator: false });

        await waitFor(() => expect(view.getAllByText('SETTINGS_READ_ONLY').length).toBeGreaterThan(0));
        expect(view.queryAllByText('SAVE')).toHaveLength(0);
        expect(view.getByRole('switch', { name: 'SUMMARY_EMAIL_ENABLED' })).toHaveAttribute('aria-disabled', 'true');
    });

    it('shows the reason a save fails', async () => {
        api.saveSettings.mockRejectedValue({ errors: [{ message: 'Refused.', type: 'logical', code: 403 }] });
        const view = renderInShell(<SettingsPage />);
        await waitFor(() => expect(view.getAllByText('SUMMARY_EMAIL_ENABLED').length).toBeGreaterThan(0));

        press(view.container, 'SAVE');

        await waitFor(() => expect(view.getAllByText('Refused.').length).toBeGreaterThan(0));
    });
});
