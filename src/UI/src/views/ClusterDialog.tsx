import React, { useEffect, useState } from 'react';
import { ACTION_VIEW, CONTROL_WIDTH, Dialog, DIALOG_SIZE, FormLayout, NOTEBAR_STATUS, STACK_DIRECTION, STACK_GAP, StackView } from '@veeam/components';
import {
    defaultMaskPlaceholder,
    FormOld,
    FormValidator,
    NoteBarSh,
    PasswordInputSh,
    Textarea,
    TextInputSh,
    useExternalFormApi,
    useGlobalLang,
    ValidationState,
} from '@veeam-vspc/shared/components';
import { useTranslation } from 'react-i18next';

import { errorMessage, useKastenApi } from '../api';
import type { ClusterInput, ClusterSummary, ClusterTestResult } from '../api';
import type { PluginLang } from '../configs/lang';
import { endpointPattern, looksLikePem, namespacePattern, tokenScopeChanged } from './cluster-form';
import { readErrorText } from './status';

interface ClusterForm {
    name: string;
    endpoint: string;
    kastenNamespace: string;
    token: string; // defaultMaskPlaceholder: a token is saved and stays as it is
    caCertificatePem: string;
}


export interface ClusterDialogProps {
    /** Absent: add a cluster. */
    clusterId?: string;
    onClose: () => void;
    onSaved: () => void;
}

export const ClusterDialog: React.FC<ClusterDialogProps> = ({ clusterId, onClose, onSaved }) => {
    const { t } = useTranslation();
    const api = useKastenApi();
    const lang = useGlobalLang<PluginLang>();
    const formApi = useExternalFormApi<ClusterForm>();
    const [validationState] = useState(() => new ValidationState());
    const [saved, setSaved] = useState<ClusterSummary>();
    const [value, setValue] = useState<ClusterForm>();
    const [loading, setLoading] = useState(false);
    const [error, setError] = useState<string>();
    const [testResult, setTestResult] = useState<ClusterTestResult>();

    useEffect(() => {
        if (!clusterId) {
            setValue({ name: '', endpoint: '', kastenNamespace: 'kasten-io', token: '', caCertificatePem: '' });
            return;
        }
        setLoading(true);
        api.getClusters()
            .then(clusters => {
                const cluster = clusters.find(item => item.id === clusterId);
                if (!cluster) {
                    setError(t($ => $.CLUSTER_NOT_FOUND));
                    return;
                }
                setSaved(cluster);
                setValue({
                    name: cluster.name,
                    endpoint: cluster.endpoint,
                    kastenNamespace: cluster.kastenNamespace,
                    // No saved token (restored from a configuration backup): nothing to keep, so the field is empty and required.
                    token: cluster.token.state === 'Missing' ? '' : defaultMaskPlaceholder,
                    caCertificatePem: cluster.caCertificatePem ?? '',
                });
            })
            .catch(reason => setError(errorMessage(reason, t($ => $.LOAD_FAILED))))
            .finally(() => setLoading(false));
    }, [api, clusterId, t]);

    const validate = (data: ClusterForm) => {
        const validator = new FormValidator(data, lang);
        validator.validate('name').string().required().maxLength(100);
        validator.validate('endpoint').string().required().match(endpointPattern, t($ => $.ENDPOINT_INVALID));
        validator.validate('kastenNamespace').string().required().maxLength(63).match(namespacePattern, t($ => $.NAMESPACE_INVALID));
        // Changing the address or the CA needs the token again: the service refuses it otherwise.
        const scopeChanged = saved !== undefined && tokenScopeChanged(saved, data);
        // The mask stands for the saved token: it passes required(), so a change of scope checks it here.
        validator
            .validate('token')
            .password(defaultMaskPlaceholder)
            .required()
            .check(token => {
                if (scopeChanged && token === defaultMaskPlaceholder) {
                    return t($ => $.TOKEN_AGAIN);
                }
                return /\s/.test(token) ? t($ => $.TOKEN_INVALID) : '';
            });
        validator
            .validate('caCertificatePem')
            .string()
            .maxLength(65536)
            .check(pem => (pem.trim() && !looksLikePem(pem) ? t($ => $.CA_INVALID) : ''));
        return validator.result();
    };

    /** The validated form as the service takes it, or undefined while a field is wrong. */
    const body = (): ClusterInput | undefined => {
        if (!formApi.validate()) {
            validationState.markAsForce();
            return undefined;
        }
        const form = formApi.value;
        // The token travels only when the user typed one.
        return {
            name: form.name.trim(),
            endpoint: form.endpoint.trim(),
            kastenNamespace: form.kastenNamespace.trim(),
            caCertificatePem: form.caCertificatePem.trim(),
            ...(form.token && form.token !== defaultMaskPlaceholder && { token: form.token.trim() }),
        };
    };

    // Reads the policies of the cluster with the form as it is. Nothing is saved.
    const test = async () => {
        const input = body();
        if (!input || loading) {
            return;
        }
        setLoading(true);
        setError(undefined);
        setTestResult(undefined);
        try {
            setTestResult(await api.testCluster({ ...input, ...(clusterId && { id: clusterId }) }));
        } catch (reason) {
            setError(errorMessage(reason, t($ => $.TEST_NOT_DONE)));
        } finally {
            setLoading(false);
        }
    };

    const save = async () => {
        const input = body();
        if (!input || loading) {
            return;
        }
        setLoading(true);
        setError(undefined);
        setTestResult(undefined);
        try {
            if (clusterId) {
                await api.update(clusterId, input);
            } else {
                await api.create(input);
            }
            onSaved();
            onClose();
        } catch (reason) {
            setError(errorMessage(reason, t($ => $.SAVE_FAILED)));
        } finally {
            setLoading(false);
        }
    };

    return (
        <Dialog
            header={clusterId ? t($ => $.EDIT_CLUSTER) : t($ => $.ADD_CLUSTER)}
            size={{ width: DIALOG_SIZE.l, height: DIALOG_SIZE.auto }}
            loading={loading}
            onRequestClose={onClose}
            actions={[
                { text: t($ => $.SAVE), onClick: () => void save(), disabled: !value || loading },
                { text: t($ => $.TEST), view: ACTION_VIEW.secondary, onClick: () => void test(), disabled: !value || loading },
                { text: t($ => $.CANCEL), view: ACTION_VIEW.secondary, onClick: onClose },
            ]}
        >
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
                {error && <NoteBarSh status={NOTEBAR_STATUS.error} compact>{error}</NoteBarSh>}
                {testResult?.succeeded && <NoteBarSh status={NOTEBAR_STATUS.success} compact>{t($ => $.TEST_SUCCEEDED)}</NoteBarSh>}
                {testResult && !testResult.succeeded && (
                    <NoteBarSh status={NOTEBAR_STATUS.error} compact>
                        {t($ => $.TEST_FAILED)} {testResult.error ? readErrorText(t, testResult.error) : testResult.message}
                    </NoteBarSh>
                )}
                {saved?.token.state === 'Missing' && <NoteBarSh status={NOTEBAR_STATUS.warning} compact>{t($ => $.TOKEN_MISSING_HINT)}</NoteBarSh>}
                <NoteBarSh status={NOTEBAR_STATUS.info} compact>{t($ => $.READ_ONLY_TOKEN_HINT)}</NoteBarSh>
                {value && (
                    <FormOld
                        value={value}
                        externalFormApi={formApi}
                        validate={validate}
                        validationState={validationState}
                        onChange={next => {
                            setValue({ ...next });
                            setTestResult(undefined);
                        }}
                    >
                        <FormLayout inlineLabel>
                            <TextInputSh name='name' label={t($ => $.FIELD_NAME)} width={CONTROL_WIDTH.full} maxLength={100} required />
                            <TextInputSh
                                name='endpoint'
                                label={t($ => $.FIELD_ENDPOINT)}
                                placeholder='https://api.cluster.example:6443'
                                width={CONTROL_WIDTH.full}
                                required
                            />
                            <TextInputSh name='kastenNamespace' label={t($ => $.FIELD_NAMESPACE)} width={CONTROL_WIDTH.m} maxLength={63} required />
                            <PasswordInputSh
                                name='token'
                                label={t($ => $.FIELD_TOKEN)}
                                autocomplete='new-password'
                                hasValueMask={clusterId && saved?.token.state !== 'Missing' ? defaultMaskPlaceholder : null}
                                width={CONTROL_WIDTH.full}
                            />
                            <Textarea
                                name='caCertificatePem'
                                label={t($ => $.FIELD_CA)}
                                placeholder='-----BEGIN CERTIFICATE-----'
                                rows={8}
                                width={CONTROL_WIDTH.full}
                            />
                        </FormLayout>
                    </FormOld>
                )}
            </StackView>
        </Dialog>
    );
};
