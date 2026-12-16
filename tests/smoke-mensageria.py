import argparse
import base64
import json
import re
import subprocess
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen
from uuid import UUID, uuid4


FILA = "processar-resultados-compose"


def compose(*arguments):
    return subprocess.check_output(["docker", "compose", *arguments], text=True).strip()


def aguardar_status(servico, rota, esperado):
    endereco = compose("port", servico, "8080")
    limite = time.monotonic() + 30
    while time.monotonic() < limite:
        try:
            with urlopen(f"http://{endereco}{rota}", timeout=2) as resposta:
                status = resposta.status
        except HTTPError as erro:
            status = erro.code
        except (URLError, ConnectionError, TimeoutError):
            status = None
        if status == esperado:
            return
        if status not in (None, 200, 503):
            raise SystemExit(f"{servico} {rota} retornou HTTP {status}; esperado {esperado}.")
        time.sleep(1)
    raise SystemExit(f"{servico} {rota} não retornou HTTP {esperado} no prazo.")


def consultar_painel(rota, endereco, autorizacao):
    requisicao = Request(f"http://{endereco}/api/{rota}", headers={"Authorization": autorizacao})
    with urlopen(requisicao, timeout=5) as resposta:
        return json.load(resposta)


def aguardar_conexoes(painel, autorizacao):
    esperadas = {"fiap-produtor-compose", "fiap-consumidor-compose"}
    limite = time.monotonic() + 15
    while time.monotonic() < limite:
        conexoes = consultar_painel("connections", painel, autorizacao)
        nomes = {conexao["client_properties"].get("connection_name") for conexao in conexoes}
        if esperadas.issubset(nomes):
            return
        time.sleep(1)
    raise SystemExit("O RabbitMQ não reportou as conexões do produtor e do consumidor.")


def configurar_painel():
    configuracao = json.loads(compose("config", "--format", "json"))
    ambiente = configuracao["services"]["rabbitmq"]["environment"]
    credencial = f'{ambiente["RABBITMQ_DEFAULT_USER"]}:{ambiente["RABBITMQ_DEFAULT_PASS"]}'
    autorizacao = "Basic " + base64.b64encode(credencial.encode()).decode()
    painel = compose("port", "rabbitmq", "15672")
    return painel, autorizacao


def verificar_topologia():
    painel, autorizacao = configurar_painel()
    fila = consultar_painel(f"queues/%2F/{FILA}", painel, autorizacao)
    if not fila["durable"] or fila["auto_delete"]:
        raise SystemExit(f"A fila {FILA} deve ser durável e permanecer após a desconexão.")
    aguardar_conexoes(painel, autorizacao)
    filas = consultar_painel("queues/%2F", painel, autorizacao)
    internas = [f for f in filas if re.fullmatch(r"fiap-produtor-bus-compose-[0-9a-f]{8}", f["name"])]
    if len(internas) != 1 or not internas[0]["exclusive"] or internas[0]["durable"]:
        raise SystemExit("O produtor deve ter uma fila interna exclusiva, temporária e identificada pelo ambiente.")


def requisitar_json(url, dados=None, cabecalhos=None, timeout=12):
    headers = {"Content-Type": "application/json", **(cabecalhos or {})}
    corpo = json.dumps(dados).encode() if dados is not None else None
    requisicao = Request(url, data=corpo, headers=headers)
    try:
        with urlopen(requisicao, timeout=timeout) as resposta:
            return resposta.status, json.load(resposta)
    except HTTPError as erro:
        with erro:
            corpo = erro.read()
            return erro.code, json.loads(corpo) if corpo else {}


def confirmar_status(acao, atual, esperado):
    if atual != esperado:
        raise SystemExit(f"{acao} retornou HTTP {atual}; esperado {esperado}.")


def ler_mensagens(painel, autorizacao, limite):
    status, mensagens = requisitar_json(
        f"http://{painel}/api/queues/%2F/{FILA}/get",
        {"count": limite, "ackmode": "ack_requeue_true", "encoding": "auto"},
        {"Authorization": autorizacao},
    )
    confirmar_status("Leitura da fila RabbitMQ", status, 200)
    return mensagens


def testar_produtor(broker_indisponivel):
    endereco = compose("port", "produtor", "8080")
    url = f"http://{endereco}/solicitacoes"
    aguardar_status("produtor", "/health", 200)
    if broker_indisponivel:
        aguardar_status("produtor", "/ready", 503)
        configuracao = json.loads(compose("config", "--format", "json"))
        ambiente = configuracao["services"]["produtor"]["environment"]
        prazo = int(ambiente["Mensageria__PrazoEnvioSegundos"])
        inicio = time.monotonic()
        status, corpo = requisitar_json(url, {"nota1": 6, "nota2": 8}, timeout=prazo + 3)
        tempo = time.monotonic() - inicio
        confirmar_status("Solicitação válida com broker parado", status, 503)
        if "solicitacaoId" in corpo:
            raise SystemExit("A API informou um ID de aceite com o broker parado.")
        status, _ = requisitar_json(url, {"nota1": 11, "nota2": 8})
        confirmar_status("Solicitação inválida com broker parado", status, 400)
        print(f"Sem broker, POST /solicitacoes respondeu 503 em {tempo:.2f}s e rejeitou notas inválidas com 400.")
        return

    aguardar_status("produtor", "/ready", 200)
    painel, autorizacao = configurar_painel()
    if ler_mensagens(painel, autorizacao, 1):
        raise SystemExit("Use um Compose de teste com a fila vazia e o consumidor desligado.")

    aceitas = {}
    for nota1, nota2 in ((6, 8), (0, 10), (6.99, 7)):
        status, corpo = requisitar_json(url, {"nota1": nota1, "nota2": nota2})
        confirmar_status("Solicitação válida", status, 202)
        identificador = str(UUID(corpo["solicitacaoId"]))
        if identificador in aceitas:
            raise SystemExit("A API reutilizou o ID de outra solicitação.")
        aceitas[identificador] = (nota1, nota2)

    for dados in (
        {},
        {"nota1": 6},
        {"nota2": 8},
        {"nota1": None, "nota2": 8},
        {"nota1": -0.01, "nota2": 8},
        {"nota1": 6, "nota2": 10.01},
        {"nota1": "6", "nota2": 8},
        {"nota1": 6, "nota2": True},
    ):
        status, _ = requisitar_json(url, dados)
        confirmar_status(f"Solicitação inválida {dados}", status, 400)

    mensagens = ler_mensagens(painel, autorizacao, len(aceitas) + 1)
    if len(mensagens) != len(aceitas):
        raise SystemExit("A fila deve conter uma mensagem por solicitação aceita.")
    recebidas = {}
    for entrega in mensagens:
        envelope = json.loads(entrega["payload"])
        mensagem = envelope["message"]
        identificador = mensagem["solicitacaoId"]
        if entrega["properties"]["correlation_id"] != identificador:
            raise SystemExit("O ID de correlação do RabbitMQ diverge do ID da mensagem.")
        recebidas[identificador] = (mensagem["nota1"], mensagem["nota2"])
    if recebidas != aceitas:
        raise SystemExit("IDs ou notas na fila divergem das solicitações aceitas.")

    logs = compose("logs", "--no-color", "produtor")
    if any(identificador not in logs for identificador in aceitas):
        raise SystemExit("O produtor não registrou os IDs das solicitações aceitas.")
    print("POST /solicitacoes: 3 aceites, 8 rejeições e 3 mensagens correlacionadas na fila.")


def aguardar_resultado(endereco, identificador, media, situacao):
    url = f"http://{endereco}/resultados/{identificador}"
    esperado = {"solicitacaoId": identificador, "media": media, "situacao": situacao}
    limite = time.monotonic() + 20
    while time.monotonic() < limite:
        status, resultado = requisitar_json(url, timeout=3)
        if status == 200:
            if resultado != esperado:
                raise SystemExit(f"Resultado {resultado}; esperado {esperado}.")
            return
        confirmar_status("Resultado pendente", status, 404)
        time.sleep(1)
    raise SystemExit(f"GET /resultados/{identificador} continuou retornando 404 após o consumo.")


def publicar_reentrega(painel, autorizacao, entrega, payload):
    status, resposta = requisitar_json(
        f"http://{painel}/api/exchanges/%2F/{FILA}/publish",
        {"properties": entrega["properties"], "routing_key": "", "payload": payload, "payload_encoding": "string"},
        {"Authorization": autorizacao},
    )
    confirmar_status("Reentrega no RabbitMQ", status, 200)
    if not resposta["routed"]:
        raise SystemExit("A reentrega não chegou à fila de resultados.")


def aguardar_reentregas(identificador):
    limite = time.monotonic() + 20
    while time.monotonic() < limite:
        linhas = compose("logs", "--no-color", "consumidor")
        if linhas.count(identificador) >= 3:
            filas = compose("exec", "-T", "rabbitmq", "rabbitmqctl", "-q", "list_queues",
                            "name", "messages_ready", "messages_unacknowledged")
            if any(linha.split() == [FILA, "0", "0"] for linha in filas.splitlines()):
                return
        time.sleep(1)
    raise SystemExit(f"O consumo e as duas reentregas de {identificador} não foram confirmados.")


def testar_consumidor():
    configuracao = json.loads(compose("config", "--format", "json"))
    if configuracao["name"] == "fiap-fase4":
        raise SystemExit("Use um projeto Compose de teste. O teste pausa e recria o consumidor.")

    aguardar_status("consumidor", "/ready", 200)
    consumidor = compose("port", "consumidor", "8080")
    status, _ = requisitar_json(f"http://{consumidor}/resultados/{uuid4()}")
    confirmar_status("Consulta de um ID desconhecido", status, 404)

    painel, autorizacao = configurar_painel()
    if ler_mensagens(painel, autorizacao, 1):
        raise SystemExit("Use um Compose de teste com a fila vazia.")
    compose("stop", "-t", "8", "consumidor")
    produtor = compose("port", "produtor", "8080")
    resultados = {}
    for nota1, nota2, media, situacao in (
        (6, 8, 7, "Aprovado"),
        (6, 7, 6.5, "Reprovado"),
        (0, 0, 0, "Reprovado"),
        (10, 10, 10, "Aprovado"),
        (6.99, 7, 6.995, "Reprovado"),
    ):
        status, resposta = requisitar_json(f"http://{produtor}/solicitacoes", {"nota1": nota1, "nota2": nota2})
        confirmar_status("Solicitação para o consumidor", status, 202)
        resultados[resposta["solicitacaoId"]] = (media, situacao)

    entregas = ler_mensagens(painel, autorizacao, len(resultados) + 1)
    if len(entregas) != len(resultados):
        raise SystemExit("A fila deveria ter uma mensagem para cada solicitação de teste.")
    compose("start", "consumidor")
    aguardar_status("consumidor", "/ready", 200)
    consumidor = compose("port", "consumidor", "8080")
    for identificador, (media, situacao) in resultados.items():
        aguardar_resultado(consumidor, identificador, media, situacao)

    primeira = entregas[0]
    envelope = json.loads(primeira["payload"])
    identificador = envelope["message"]["solicitacaoId"]
    publicar_reentrega(painel, autorizacao, primeira, primeira["payload"])
    envelope["message"].update(nota1=0, nota2=1)
    publicar_reentrega(painel, autorizacao, primeira, json.dumps(envelope))
    aguardar_reentregas(identificador)
    aguardar_resultado(consumidor, identificador, *resultados[identificador])

    compose("up", "-d", "--no-deps", "--force-recreate", "consumidor")
    aguardar_status("consumidor", "/ready", 200)
    consumidor = compose("port", "consumidor", "8080")
    for identificador, (media, situacao) in resultados.items():
        aguardar_resultado(consumidor, identificador, media, situacao)

    print("Consumidor: 404 para ID desconhecido, 5 resultados corretos, 2 reentregas e persistência após recriar o container.")


def main():
    parser = argparse.ArgumentParser(description="Verifica as APIs e a mensageria local no Compose.")
    parser.add_argument("--broker-indisponivel", action="store_true")
    modo = parser.add_mutually_exclusive_group()
    modo.add_argument("--produtor", action="store_true")
    modo.add_argument("--consumidor", action="store_true")
    argumentos = parser.parse_args()
    local = "rabbitmq" in compose("config", "--services").splitlines()
    if not local and (argumentos.produtor or argumentos.consumidor or argumentos.broker_indisponivel):
        parser.error("Esses modos exigem COMPOSE_FILE=compose.yaml:compose.local.yaml.")
    if argumentos.produtor:
        testar_produtor(argumentos.broker_indisponivel)
        return
    if argumentos.consumidor:
        if argumentos.broker_indisponivel:
            parser.error("--consumidor exige o RabbitMQ rodando.")
        testar_consumidor()
        return

    prontidao_esperada = 503 if argumentos.broker_indisponivel else 200
    for aplicacao in ("produtor", "consumidor"):
        aguardar_status(aplicacao, "/health", 200)
        aguardar_status(aplicacao, "/ready", prontidao_esperada)

    if argumentos.broker_indisponivel:
        print("Produtor e consumidor retornaram HTTP 200 em /health e 503 em /ready.")
        return

    if not local:
        produtor = compose("port", "produtor", "8080")
        consumidor = compose("port", "consumidor", "8080")
        status, resposta = requisitar_json(f"http://{produtor}/solicitacoes", {"nota1": 6, "nota2": 8})
        confirmar_status("Envio ao cluster", status, 202)
        aguardar_resultado(consumidor, resposta["solicitacaoId"], 7, "Aprovado")
        print("Envio ao RabbitMQ compartilhado e consulta do resultado verificados.")
        return

    verificar_topologia()
    print("Produtor e consumidor prontos, com conexões ativas e fila durável no RabbitMQ.")


if __name__ == "__main__":
    main()
