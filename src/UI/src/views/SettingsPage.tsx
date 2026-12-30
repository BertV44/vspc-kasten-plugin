import React, { useCallback, useEffect, useState } from 'react';
import { Button, NOTEBAR_STATUS, STACK_DIRECTION, STACK_GAP, StackView, Toggle } from '@veeam/components';
import { Heading, NoteBarSh, PortalSpinner, useGlobalAppData } from '@veeam-vspc/shared/components';
import { observer } from 'mobx-react-lite';
import { useTranslation } from 'react-i18next';

import { errorMessage, useKastenApi } from '../api';
import type { PluginSettings } from '../api';
import { HelpText, Panel } from './Panel';

interface Note {
    status: NOTEBAR_STATUS;
    text: string;
}

/**
 * The plugin settings. The Portal Operator sees them and cannot save (the service refuses it with 403). A setting
 * whose feature the service does not offer is not shown.
 */
export const SettingsPage: React.FC = observer(() => {
    const { t } = useTranslation();
    const api = useKastenApi();
    const { portalUser } = useGlobalAppData();
    const canChange = portalUser?.isPortalAdministrator() ?? false;
    const [settings, setSettings] = useState<PluginSettings>();
    const [busy, setBusy] = useState(false);
    const [note, setNote] = useState<Note>();

    const load = useCallback(() => {
        api.getSettings()
            .then(loaded => {
                setSettings(loaded);
                setNote(undefined);
            })
            .catch(reason => setNote({ status: NOTEBAR_STATUS.error, text: errorMessage(reason, t($ => $.SETTINGS_LOAD_FAILED)) }));
    }, [api, t]);

    useEffect(() => load(), [load]);

    const save = async () => {
        if (!settings || busy) {
            return;
        }
        setBusy(true);
        setNote(undefined);
        try {
            // Only the settings that are shown travel: the others keep their stored value.
            const saved = await api.saveSettings({
                summaryEmailEnabled: settings.summaryEmailEnabled,
                summaryEmailOnlyWithProblems: settings.summaryEmailOnlyWithProblems,
                ...(settings.features.perPolicyAlarms && { perPolicyAlarmsEnabled: settings.perPolicyAlarmsEnabled }),
                ...(settings.features.billing && { billingEnabled: settings.billingEnabled }),
            });
            setSettings(saved);
            setNote({ status: NOTEBAR_STATUS.success, text: t($ => $.SETTINGS_SAVED) });
        } catch (reason) {
            setNote({ status: NOTEBAR_STATUS.error, text: errorMessage(reason, t($ => $.SETTINGS_SAVE_FAILED)) });
        } finally {
            setBusy(false);
        }
    };

    if (!settings && !note) {
        return <PortalSpinner />;
    }

    return (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
            {note && <NoteBarSh status={note.status} compact>{note.text}</NoteBarSh>}
            {settings && (
                <>
                    {!canChange && <NoteBarSh status={NOTEBAR_STATUS.info} compact>{t($ => $.SETTINGS_READ_ONLY)}</NoteBarSh>}

                    <Panel>
                        <Heading level={2}>{t($ => $.SUMMARY_EMAIL)}</Heading>
                        <Toggle
                            value={settings.summaryEmailEnabled}
                            disabled={!canChange || busy}
                            onChange={summaryEmailEnabled => setSettings({ ...settings, summaryEmailEnabled })}
                        >
                            {t($ => $.SUMMARY_EMAIL_ENABLED)}
                        </Toggle>
                        <HelpText>{t($ => $.SUMMARY_EMAIL_HELP)}</HelpText>
                        <Toggle
                            value={settings.summaryEmailOnlyWithProblems}
                            disabled={!canChange || busy || !settings.summaryEmailEnabled}
                            onChange={summaryEmailOnlyWithProblems => setSettings({ ...settings, summaryEmailOnlyWithProblems })}
                        >
                            {t($ => $.SUMMARY_EMAIL_ONLY_PROBLEMS)}
                        </Toggle>
                        <HelpText>{t($ => $.SUMMARY_EMAIL_ONLY_PROBLEMS_HELP)}</HelpText>
                    </Panel>

                    {settings.features.perPolicyAlarms && (
                        <Panel>
                            <Heading level={2}>{t($ => $.PER_POLICY_ALARMS)}</Heading>
                            <Toggle
                                value={settings.perPolicyAlarmsEnabled}
                                disabled={!canChange || busy}
                                onChange={perPolicyAlarmsEnabled => setSettings({ ...settings, perPolicyAlarmsEnabled })}
                            >
                                {t($ => $.PER_POLICY_ALARMS_ENABLED)}
                            </Toggle>
                            <HelpText>{t($ => $.PER_POLICY_ALARMS_HELP)}</HelpText>
                        </Panel>
                    )}

                    {settings.features.billing && (
                        <Panel>
                            <Heading level={2}>{t($ => $.BILLING)}</Heading>
                            <Toggle
                                value={settings.billingEnabled}
                                disabled={!canChange || busy}
                                onChange={billingEnabled => setSettings({ ...settings, billingEnabled })}
                            >
                                {t($ => $.BILLING_ENABLED)}
                            </Toggle>
                            <HelpText>{t($ => $.BILLING_HELP)}</HelpText>
                        </Panel>
                    )}

                    {canChange && (
                        <StackView>
                            <Button disabled={busy} onClick={() => void save()}>{t($ => $.SAVE)}</Button>
                        </StackView>
                    )}
                </>
            )}
        </StackView>
    );
});
