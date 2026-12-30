#!/usr/bin/env bash
set -euo pipefail

INSTANCE="${INSTANCE:-1}"
APPLICATION_DATA_DIRECTORY="${APPLICATION_DATA_DIRECTORY:-Adapters/Platform}"
HTTPS_PORT="${HTTPS_PORT:-5590}"
BIND_ADDRESS="${BIND_ADDRESS:-0.0.0.0}"
CORS_ALLOWED_ORIGINS_JSON="${CORS_ALLOWED_ORIGINS_JSON:-[\"https://ui.example.com\",\"https://ops.example.com\"]}"
CONTENT_SECURITY_POLICY="${CONTENT_SECURITY_POLICY:-default-src 'none'; frame-ancestors 'none'}"
API_ALLOWED_HOSTS_JSON="${API_ALLOWED_HOSTS_JSON:-[\"localhost\",\"127.0.0.1\"]}"
HOST_EXE_PATH="${HOST_EXE_PATH:-./AdapterFramework.Data.System.Host}"

exec "$HOST_EXE_PATH" \
  "--instance:${INSTANCE}" \
  "--applicationdatadirectory:${APPLICATION_DATA_DIRECTORY}" \
  "--port:${HTTPS_PORT}" \
  "--bindaddress:${BIND_ADDRESS}" \
  "--corsallowedorigins:${CORS_ALLOWED_ORIGINS_JSON}" \
  "--securitycsp:${CONTENT_SECURITY_POLICY}" \
  "--apiallowedhosts:${API_ALLOWED_HOSTS_JSON}"
