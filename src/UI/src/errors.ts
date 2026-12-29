/**
 * The text of a failed call. The transport rejects with the service's body,
 * `{ errors: [{ message, type, code }] }`, or with an Error.
 */
export const errorMessage = (reason: unknown, fallback: string): string => {
    const errors = (reason as { errors?: Array<{ message?: unknown }> } | null | undefined)?.errors;
    const message = Array.isArray(errors) ? errors.find(item => typeof item?.message === 'string' && item.message)?.message : undefined;
    if (typeof message === 'string') {
        return message;
    }
    return reason instanceof Error && reason.message ? reason.message : fallback;
};
