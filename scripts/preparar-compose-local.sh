#!/bin/sh
set -eu
cd "$(dirname "$0")/.."

# O Compose lê o .env antes de criar os serviços.
if [ ! -e .env ]; then
    umask 077
    set -C
    senha=$(openssl rand -hex 24)
    printf 'RABBITMQ_DEFAULT_USER=fiap\nRABBITMQ_DEFAULT_PASS=%s\n' "$senha" > .env
fi
