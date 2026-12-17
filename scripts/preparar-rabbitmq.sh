#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
umask 077

cluster() { kubectl --context docker-desktop "$@"; }
broker() { cluster -n rabbitmq exec rabbitmq-server-0 -c rabbitmq -- rabbitmqctl -q "$@"; }
secret() { cluster -n fiap-fase4 get secret rabbitmq-credenciais "$@"; }

modo=${1:-manual}
[[ "$modo" == manual || "$modo" == --operator ]] || { echo "Uso: $0 [--operator]" >&2; exit 2; }
usuarios=$(broker list_users)
if [[ -z $(cluster get namespace fiap-fase4 --ignore-not-found -o name) ]]; then
    cluster create -f k8s/namespace.yaml
fi
existente=$(secret --ignore-not-found -o name)
if [[ -z "$existente" ]]; then
    if grep -Eq '^fiap-fase4[[:space:]]' <<< "$usuarios"; then
        echo 'Usuário já cadastrado. Restaure o Secret correspondente antes de continuar.' >&2
        exit 1
    fi
    senha=$(openssl rand -hex 24)
    printf 'RabbitMq__User=fiap-fase4\nRabbitMq__Pass=%s\n' "$senha" |
        cluster -n fiap-fase4 create secret generic rabbitmq-credenciais --from-env-file=/dev/stdin
fi
usuario=$(secret -o jsonpath='{.data.RabbitMq__User}' | base64 -d)
senha=$(secret -o jsonpath='{.data.RabbitMq__Pass}' | base64 -d)
if [[ "$usuario" != fiap-fase4 || ! "$senha" =~ ^[a-f0-9]{48}$ ]]; then
    echo 'O Secret existente não corresponde ao usuário e formato deste script.' >&2
    exit 1
fi

if [[ "$modo" == --operator ]]; then
    # Vhosts legados foram criados pelo rabbitmqctl e podem não ter acesso para o operador.
    vhosts=$(broker list_vhosts name)
    if grep -Fxq fiap-fase4 <<< "$vhosts"; then
        operador=$(cluster -n rabbitmq get secret rabbitmq-default-user -o jsonpath='{.data.username}' | base64 -d)
        permissoes=$(broker list_user_permissions "$operador")
        if ! grep -Eq '^fiap-fase4[[:space:]]' <<< "$permissoes"; then
            recurso='^processar-resultados-k8s$'
            broker set_permissions -p fiap-fase4 "$operador" "$recurso" "$recurso" "$recurso"
        fi
    fi
    # O operador usa chaves diferentes das opções .NET. Nunca passe a senha como argumento.
    secret -o json | python3 -c '
import json, sys
data = json.load(sys.stdin)["data"]
json.dump({
    "apiVersion": "v1", "kind": "Secret",
    "metadata": {"name": "rabbitmq-topology", "namespace": "fiap-fase4",
                 "labels": {"rabbitmq.com/topology-operator": "true"}},
    "data": {"username": data["RabbitMq__User"], "password": data["RabbitMq__Pass"]}
}, sys.stdout)' | cluster apply --server-side --field-manager=fiap-bootstrap -f -
    exit 0
fi

# O Compose e a base sem o operador ainda podem preparar o broker local.
vhosts=$(broker list_vhosts name)
if ! grep -Fxq fiap-fase4 <<< "$vhosts"; then
    broker add_vhost fiap-fase4
fi
if ! grep -Eq '^fiap-fase4[[:space:]]' <<< "$usuarios"; then
    # O RabbitMQ usa quatro bytes de salt seguidos do SHA-256 de salt + senha.
    # Passe apenas o hash ao kubectl, mantendo a senha fora dos argumentos.
    hash=$(printf %s "$senha" | python3 -c '
import base64, hashlib, os, sys
salt = os.urandom(4)
print(base64.b64encode(salt + hashlib.sha256(salt + sys.stdin.buffer.read()).digest()).decode())
')
    broker add_user "$usuario" "$hash" --pre-hashed-password
fi
broker set_permissions -p fiap-fase4 "$usuario" '.*' '.*' '.*'

arquivo=$(mktemp .rabbitmq.XXXXXX)
trap 'rm -f "$arquivo"' EXIT
printf 'RabbitMq__Host=host.docker.internal\nRabbitMq__Port=5672\nRabbitMq__VHost=fiap-fase4\nRabbitMq__User=%s\nRabbitMq__Pass=%s\n' "$usuario" "$senha" > "$arquivo"
mv "$arquivo" .env.rabbitmq
