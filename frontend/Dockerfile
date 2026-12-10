# syntax=docker/dockerfile:1
FROM nginx:stable-alpine

ENV BACKEND_BASE_URL=http://backend:8080 \
    NGINX_ENVSUBST_FILTER=^BACKEND_BASE_URL$

WORKDIR /usr/share/nginx/html
COPY index.html ./
COPY assets/ assets/
COPY css/ css/
COPY js/ js/
COPY pages/ pages/

# Đặt URL mặc định theo origin của Nginx trong bản frontend đóng gói.
RUN sed -i 's|"http://localhost:5225/api"|(window.location.origin + "/api")|g' \
    js/common/api.js \
    && grep -Fq 'window.location.origin + "/api"' js/common/api.js

COPY <<'NGINX' /etc/nginx/templates/default.conf.template
server {
    listen 80;
    root /usr/share/nginx/html;
    index index.html;

    proxy_http_version 1.1;
    proxy_ssl_server_name on;
    proxy_ssl_verify on;
    proxy_ssl_trusted_certificate /etc/ssl/certs/ca-certificates.crt;
    proxy_ssl_verify_depth 3;

    location ^~ /.well-known/acme-challenge/ {
        root /var/www/certbot;
        try_files $uri =404;
    }

    location /api/ {
        proxy_pass ${BACKEND_BASE_URL};
        proxy_buffering off;
        proxy_read_timeout 120s;
    }

    location /hubs/ {
        access_log off;
        proxy_pass ${BACKEND_BASE_URL};
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_read_timeout 120s;
    }
}
NGINX
