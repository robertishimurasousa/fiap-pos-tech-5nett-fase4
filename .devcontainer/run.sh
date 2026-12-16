#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

if [[ ! -f .env.rabbitmq ]]; then
    echo "Execute bash scripts/preparar-rabbitmq.sh no host antes de iniciar." >&2
    exit 1
fi
while IFS= read -r variavel; do
    export "$variavel"
done < .env.rabbitmq

export Mensageria__Fila=processar-resultados-dev

dotnet build Fiap.Fase4.slnx
dotnet run --no-build --project src/Consumidor.Api -- --RabbitMq:SomenteTopologia=true --RabbitMq:ConnectionName=fiap-topologia-dev

# Encerre as três aplicações juntas ao sair ou interromper com Ctrl+C.
pids=()
encerrar() {
    kill "${pids[@]}" 2>/dev/null || true
    wait
}
trap encerrar EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

iniciar() {
    local projeto=$1 porta=$2
    shift 2
    dotnet run --no-build --project "src/$projeto" -- --urls "http://127.0.0.1:$porta" "$@" &
    pids+=("$!")
}

iniciar Consumidor.Api 5082 --RabbitMq:ConnectionName=fiap-consumidor-dev
iniciar Produtor.Api 5081 --RabbitMq:ConnectionName=fiap-produtor-dev --Mensageria:Ambiente=dev
iniciar Frontend 5080
wait -n
