#!/bin/sh
set -eu

cd "$(dirname "$0")/.."

verificar_http() {
    servico=$1
    porta_interna=$2
    rota=$3
    endereco=$(docker compose port "$servico" "$porta_interna")
    status=$(curl --silent --show-error --max-time 5 --retry 3 --retry-all-errors \
        --output /dev/null --write-out '%{http_code}' "http://$endereco$rota")
    if [ "$status" != 200 ]; then
        printf '%s %s retornou HTTP %s (esperado 200)\n' "$servico" "$rota" "$status" >&2
        return 1
    fi
    printf '%s %s retornou HTTP 200\n' "$servico" "$rota"
}

verificar_http produtor 8080 /health
verificar_http consumidor 8080 /health
verificar_http frontend 8080 /health
verificar_http frontend 8080 /
verificar_http produtor 8080 /ready
verificar_http consumidor 8080 /ready
if docker compose config --services | grep -qx rabbitmq; then
    docker compose exec -T rabbitmq rabbitmq-diagnostics -q ping
    verificar_http rabbitmq 15672 /
fi
