import React, { useEffect, useMemo, useState } from 'react';
import { ACTION_VIEW, CONTROL_WIDTH, createSearchableControl, Dialog, DIALOG_SIZE, FormLayout, NOTEBAR_STATUS, STACK_DIRECTION, STACK_GAP, StackView } from '@veeam/components';
import {
    ComboboxSh,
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
import type { ClusterInput, ClusterSummary, ClusterTestResult, CompanyList } from '../api';
import type { PluginLang } from '../configs/lang';
import { companyChoices, endpointPattern, looksLikePem, namespacePattern, tokenScopeChanged } from './cluster-form';
import { readErrorText } from './status';

interface ClusterForm {
    name: string;
    endpoint: string;
    kastenNamespace: string;
    token: string; // defaultMaskPlaceholder: a token is saved and stays as it is
    caCertificatePem: string;
    companyUid: string; // empty: no company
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
    const [companies, setCompanies] = useState<CompanyList>();
    const [companiesFailed, setCompaniesFailed] = useState(false);

    useEffect(() => {
        if (!clusterId) {
            setValue({ name: '', endpoint: '', kastenNamespace: 'kasten-io', token: '', caCertificatePem: '', companyUid: '' });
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
                    companyUid: cluster.companyUid ?? '',
                });
            })
            .catch(reason => setError(errorMessage(reason, t($ => $.LOAD_FAILED))))
            .finally(() => setLoading(false));
    }, [api, clusterId, t]);

    // The service reads the companies from VSPC; a failure leaves the list empty and the saved link as it is.
    useEffect(() => {
        let current = true;
        api.getCompanies()
            .then(list => current && setCompanies(list))
            .catch(() => current && setCompaniesFailed(true));
        return () => {
            current = false;
        };
    }, [api]);

    const choices = useMemo(
        () => companyChoices(companies?.items ?? [], saved?.companyUid ? { uid: saved.companyUid, name: saved.companyName } : undefined, t($ => $.NO_COMPANY), uid => t($ => $.COMPANY_UNKNOWN, { uid })),
        [companies, saved, t],
    );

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
            companyUid: form.companyUid || null,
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
            // The test reads the cluster only: the company is not part of it.
            const { companyUid: _company, ...fields } = input;
            setTestResult(await api.testCluster({ ...fields, ...(clusterId && { id: clusterId }) }));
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
                {companiesFailed && <NoteBarSh status={NOTEBAR_STATUS.warning} compact>{t($ => $.COMPANIES_LOAD_FAILED)}</NoteBarSh>}
                {companies?.truncated && <NoteBarSh status={NOTEBAR_STATUS.info} compact>{t($ => $.COMPANIES_TRUNCATED, { count: companies.items.length })}</NoteBarSh>}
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
                            <ComboboxSh
                                name='companyUid'
                                label={t($ => $.FIELD_COMPANY)}
                                data={choices}
                                valueGetter={choice => choice.uid}
                                textGetter={choice => choice.name}
                                controlRenderer={createSearchableControl()}
                                isLoading={!companies && !companiesFailed}
                                helpText={t($ => $.COMPANY_HELP)}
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
