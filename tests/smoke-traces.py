"""Valida uma solicitação real pelo Gateway com o Tempo encaminhado para localhost."""
import json
import os
import re
import subprocess
import time
from urllib.error import HTTPError
from urllib.request import urlopen
from uuid import UUID


def frontend(rota, dados=None):
    # Usa a cadeia de confiança do curl do Mac para o certificado local.
    comando = ["curl", "-fsS", "--max-time", "40", "-D", "-", "-o", "-"]
    if dados:
        comando += ["-H", "Content-Type: application/json", "-d", json.dumps(dados)]
    saida = subprocess.check_output(comando + ["https://fiap-fase-4.local.br/api/" + rota], text=True)
    cabecalho, corpo = saida.rsplit("\n\n", 1)
    return cabecalho, json.loads(corpo)


def spans(trace):
    for lote in trace.get("batches", trace.get("resourceSpans", [])):
        servico = next(a["value"]["stringValue"] for a in lote["resource"]["attributes"]
                       if a["key"] == "service.name")
        for grupo in lote["scopeSpans"]:
            for span in grupo["spans"]:
                yield servico, span


def verificar(trace, solicitacao):
    # Percorre a árvore a partir da gravação. Não depende da ordem dos lotes no Tempo.
    por_id = {s["spanId"]: (nome, s) for nome, s in spans(trace)}
    atual = next((s["spanId"] for nome, s in por_id.values()
                  if nome == "fiap-consumidor" and s["name"] == "INSERT resultados"), None)
    caminho = []
    correlacao = set()
    while atual in por_id:
        nome, span = por_id.pop(atual)
        atributos = {a["key"]: a["value"].get("stringValue") for a in span.get("attributes", [])}
        if "fiap.solicitacao.id" in atributos:
            if atributos["fiap.solicitacao.id"] != solicitacao:
                raise SystemExit("A solicitação no trace diverge do aceite HTTP.")
            correlacao.add(nome)
        if atributos.get("messaging.operation") == "send" and atributos.get("messaging.system") != "rabbitmq":
            raise SystemExit("O envio não identificou o RabbitMQ.")
        caminho.append((nome, span["name"]))
        atual = span.get("parentSpanId")
    caminho.reverse()
    fila = "processar-resultados-k8s"
    etapas = [
        ("local-gateway", "POST"),
        ("fiap-frontend", "POST /api/solicitacoes"),
        ("fiap-produtor", "POST /solicitacoes"),
        ("fiap-produtor", fila + " send"),
        ("fiap-consumidor", fila + " receive"),
        ("fiap-consumidor", fila + " process"),
        ("fiap-consumidor", "INSERT resultados"),
    ]
    return (correlacao == {"fiap-produtor", "fiap-consumidor"}
            and [item for item in caminho if item in etapas] == etapas)


def main():
    tempo = os.getenv("TEMPO_URL", "http://127.0.0.1:13200")
    with urlopen(tempo + "/ready", timeout=5):
        pass
    cabecalho, aceite = frontend("solicitacoes", {"nota1": 7, "nota2": 9})
    identificador = re.search(r"(?im)^x-trace-id: ([0-9a-f]{32})$", cabecalho)
    if not identificador:
        raise SystemExit("O frontend não retornou X-Trace-Id.")
    trace_id = identificador[1]
    solicitacao = str(UUID(aceite["solicitacaoId"]))
    print(f"Trace ID {trace_id} | Solicitação {solicitacao}", flush=True)
    limite = time.monotonic() + 60
    while time.monotonic() < limite:
        try:
            with urlopen(f"{tempo}/api/traces/{trace_id}", timeout=5) as resposta:
                if verificar(json.load(resposta), solicitacao):
                    _, resultado = frontend("resultados/" + solicitacao)
                    if resultado["solicitacaoId"] != solicitacao or resultado["media"] != 8:
                        raise SystemExit("Resultado inesperado.")
                    print("Trace completo e resultado confirmado.")
                    return
        except HTTPError as erro:
            if erro.code != 404:
                raise
        time.sleep(2)
    raise SystemExit("O Tempo não apresentou a cadeia completa em 60 segundos.")


if __name__ == "__main__":
    main()
