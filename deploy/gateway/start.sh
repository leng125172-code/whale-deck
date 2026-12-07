#!/bin/sh
set -eu

envsubst \
  '${WHALEDECK_TITLE} ${WHALEDECK_BACKEND_VERSION} ${WHALEDECK_API_BASE_URL} ${WHALEDECK_AUTHENTIK_URL} ${WHALEDECK_GITLAB_URL}' \
  < /usr/share/nginx/runtime-config.template.js \
  > /tmp/runtime-config.js

/usr/local/bin/whaledeck-gateway-https

exec nginx -g 'daemon off;'
