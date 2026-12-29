#!/bin/sh
# Checks the read-only access of the VSPC Kasten plugin on one cluster, with the plugin's own token.
# Community project, not supported by Veeam. Read-only: this script changes nothing on the cluster.
#
# Usage: KUBE_SERVER=https://api.cluster.example:6443 KUBE_CA=ca.pem KUBE_TOKEN_FILE=token \
#        [KASTEN_NAMESPACE=kasten-io] sh scripts/verify-kasten-access.sh
# Uses oc; KUBECTL=kubectl uses kubectl instead.

set -eu

: "${KUBE_SERVER:?Set KUBE_SERVER to the API address}"
: "${KUBE_CA:?Set KUBE_CA to the PEM file of the API server CA}"
: "${KUBE_TOKEN_FILE:?Set KUBE_TOKEN_FILE to the file that holds the token}"
NS="${KASTEN_NAMESPACE:-kasten-io}"
CLI="${KUBECTL:-oc}"

# A kubeconfig of its own, readable by the current user only, so the token is neither a command-line
# argument (visible in the process list) nor written into the caller's kubeconfig.
umask 077
KUBECONFIG="$(mktemp)"
export KUBECONFIG
trap 'rm -f "$KUBECONFIG"' EXIT INT TERM
"$CLI" config set-cluster target --server="$KUBE_SERVER" --certificate-authority="$KUBE_CA" --embed-certs=true >/dev/null
"$CLI" config set-credentials reader --token="$(cat "$KUBE_TOKEN_FILE")" >/dev/null
"$CLI" config set-context target --cluster=target --user=reader >/dev/null
"$CLI" config use-context target >/dev/null

failed=0

echo "Reads the plugin needs (expected: allowed)"
for path in \
    "/apis/config.kio.kasten.io/v1alpha1/namespaces/$NS/policies" \
    "/apis/config.kio.kasten.io/v1alpha1/namespaces/$NS/profiles" \
    "/apis/reporting.kio.kasten.io/v1alpha1/namespaces/$NS/reports" \
    "/apis/actions.kio.kasten.io/v1alpha1/runactions" \
    "/apis/actions.kio.kasten.io/v1alpha1/backupactions" \
    "/apis/actions.kio.kasten.io/v1alpha1/exportactions" \
    "/apis/apps.kio.kasten.io/v1alpha1/restorepoints"; do
    if "$CLI" get --raw "$path?limit=1" >/dev/null 2>&1; then
        echo "  ok      $path"
    else
        echo "  FAILED  $path"
        failed=1
    fi
done

echo "Access the plugin must not have (expected: refused)"
for path in \
    "/api/v1/namespaces/$NS/secrets" \
    "/apis/actions.kio.kasten.io/v1alpha1/restoreactions"; do
    if "$CLI" get --raw "$path?limit=1" >/dev/null 2>&1; then
        echo "  FAILED  $path is readable"
        failed=1
    else
        echo "  ok      $path refused"
    fi
done

for check in "create policies.config.kio.kasten.io" "patch policies.config.kio.kasten.io" \
    "delete policies.config.kio.kasten.io" "create runactions.actions.kio.kasten.io" "get secrets"; do
    # shellcheck disable=SC2086
    if [ "$("$CLI" auth can-i $check -n "$NS" 2>/dev/null || true)" = "yes" ]; then
        echo "  FAILED  can $check"
        failed=1
    else
        echo "  ok      cannot $check"
    fi
done

exit "$failed"
