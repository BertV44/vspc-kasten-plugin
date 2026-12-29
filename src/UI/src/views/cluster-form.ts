// The checks of the cluster form, kept free of React so that they run in plain tests. They mirror the
// service (ClustersController.Apply), which checks every body again.

/** https://host or https://host:port, with no path, user, query or fragment. */
export const endpointPattern = /^https:\/\/[^/\s@?#:]+(:\d{1,5})?\/?$/i;

/** A Kubernetes namespace name (DNS label), 63 characters at most. */
export const namespacePattern = /^[a-z0-9]([-a-z0-9]*[a-z0-9])?$/;

export const looksLikePem = (text: string): boolean => text.includes('-----BEGIN CERTIFICATE-----');

/**
 * Whether a change moves the token to another server or trust: the service then refuses to keep the
 * saved token, so the form asks for it. The service stores the address without a trailing slash.
 */
export const tokenScopeChanged = (
    saved: { endpoint: string; caCertificatePem?: string | null },
    form: { endpoint: string; caCertificatePem: string },
): boolean =>
    form.endpoint.trim().replace(/\/$/, '').toLowerCase() !== saved.endpoint.toLowerCase()
    || form.caCertificatePem.trim() !== (saved.caCertificatePem ?? '').trim();
