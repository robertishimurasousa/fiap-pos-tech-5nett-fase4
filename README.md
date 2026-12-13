# FIAP 5NETT — Fase 4

Atividade substitutiva da **Pós Tech em Arquitetura de Sistemas .NET com Azure**. O projeto demonstra a comunicação assíncrona entre dois microsserviços ASP.NET Core com MassTransit e RabbitMQ. Uma tela permite enviar duas notas e consultar o resultado pelo identificador recebido no envio.

[Arquitetura](#arquitetura) · [Cenário e contratos](#cenário-e-contratos) · [Dev Container](#dev-container-no-vs-code) · [Docker Compose](#execução-no-docker-compose) · [Kubernetes](#execução-no-kubernetes) · [APM no New Relic](#monitorar-os-serviços-net-no-new-relic) · [Imagens no Docker Hub](#imagens-no-docker-hub) · [Validação](#validação) · [Vídeo e PDF](#demonstração-em-vídeo)

O fluxo foi validado localmente no Docker Compose e no Kubernetes do Docker Desktop.

## Arquitetura

![O frontend envia as notas ao produtor e consulta o consumidor. O produtor envia uma mensagem pelo MassTransit à fila do RabbitMQ. O consumidor processa a mensagem e grava o resultado no SQLite.](docs/images/fluxo-mensageria.png)

| Caminho | Responsabilidade |
| --- | --- |
| [`src/Frontend/`](src/Frontend/) | Entrega a página e encaminha as chamadas HTTP do navegador às APIs. |
| [`src/Produtor.Api/`](src/Produtor.Api/) | Valida as notas, gera o ID e envia a mensagem à fila pelo MassTransit. |
| RabbitMQ | Mantém a fila durável `processar-resultados` e entrega as mensagens quando o consumidor está disponível. |
| [`src/Consumidor.Api/`](src/Consumidor.Api/) | Consome a mensagem, calcula o resultado, persiste em SQLite e expõe a consulta pelo ID. |
| [`src/Contratos/`](src/Contratos/) | Define a mensagem compartilhada pelas duas APIs. |
| [`compose.yaml`](compose.yaml) e [`k8s/`](k8s/) | Descrevem os ambientes locais. O serviço ou Job `topologia` provisiona a fila. |
| [`tests/`](tests/) | Reúne as verificações de ambiente, mensageria e navegador. |

O navegador chama o próprio frontend em `/api/solicitacoes` e `/api/resultados/{id}`. O servidor ASP.NET Core do frontend encaminha o envio à API produtora e a consulta à API consumidora. As duas APIs comunicam-se por RabbitMQ. O mesmo ID aparece na aceitação HTTP, na mensagem, nos logs e no resultado persistido.

As aplicações usam o [Dockerfile compartilhado](Dockerfile), com uma imagem por projeto. O Compose constrói as imagens durante a subida. No Kubernetes do Docker Desktop, use imagens construídas localmente ou as [imagens publicadas no Docker Hub](#implantar-com-as-imagens-do-docker-hub).

## Cenário e contratos

A tela aceita duas notas de **0 a 10**, inclusive. A média aritmética é calculada em decimal. A situação é **Aprovado** para média igual ou superior a 7 e **Reprovado** para média inferior a 7. A classificação usa a média antes de qualquer formatação.

| Notas | Média | Comportamento |
| --- | --- | --- |
| 6 e 8 | 7 | Aprovado no limite |
| 6,99 e 7 | 6,995 | Reprovado, com a precisão decimal preservada |
| 0 e 10 | 5 | Reprovado, com ambos os extremos aceitos |
| 11 e 8 | | A tela bloqueia o envio. A API rejeita a entrada com HTTP `400`. |

| Serviço e rota | Respostas |
| --- | --- |
| Produtor · `POST /solicitacoes` | `202` com `solicitacaoId` após a confirmação do RabbitMQ, `400` para entradas inválidas, `503` se o envio ficar sem confirmação. |
| Consumidor · `GET /resultados/{id}` | `200` com o resultado, `404` enquanto o ID estiver sem resultado ou for desconhecido. |
| Frontend · `POST /api/solicitacoes` | Repassa a solicitação ao produtor. |
| Frontend · `GET /api/resultados/{id}` | Repassa a consulta ao consumidor. A tela consulta automaticamente por até 30 segundos e oferece **Consultar novamente** para retomar pelo mesmo ID. |

No corpo JSON, envie `nota1` e `nota2` como números. O consumidor calcula a média a partir dos valores da mensagem. O SQLite usa o ID como chave, e uma nova entrega com o mesmo ID preserva o primeiro resultado gravado.

### Referência interativa das APIs com Scalar

Com o Compose em execução, abra a referência da API na porta local correspondente. O ASP.NET Core gera o contrato OpenAPI, e o Scalar usa esse documento para mostrar as operações e executar requisições de teste.

| API | Scalar | OpenAPI |
| --- | --- | --- |
| Produtora | [Referência interativa](http://127.0.0.1:5081/scalar/v1) | [JSON](http://127.0.0.1:5081/openapi/v1.json) |
| Consumidora | [Referência interativa](http://127.0.0.1:5082/scalar/v1) | [JSON](http://127.0.0.1:5082/openapi/v1.json) |

No Scalar da produtora, envie `{"nota1": 6, "nota2": 8}` em `POST /solicitacoes`. Copie o `solicitacaoId` da resposta `202` e use-o em `GET /resultados/{solicitacaoId}` no Scalar da consumidora. Consulte novamente se o processamento ainda estiver pendente e a primeira consulta retornar `404`.

O Compose habilita a documentação por padrão. Para desligá-la, configure `FASE4_DOCUMENTACAO_APIS=false` no `.env` e execute `docker compose up -d`. Fora do Compose, as referências ficam habilitadas em `Development` e podem ser controladas com `Documentacao__Habilitada`. As portas da tabela são as padrão do Compose.

Para conferir as páginas e os contratos no Compose, execute da raiz do repositório após iniciar o ambiente.

```sh
python3 tests/smoke-openapi.py
```

### Exemplo HTTP no Compose

Depois de iniciar o ambiente nas portas padrão, envie duas notas à API produtora.

```sh
curl -i http://127.0.0.1:5081/solicitacoes \
  -H 'Content-Type: application/json' \
  -d '{"nota1":6,"nota2":8}'
```

Copie o `solicitacaoId` retornado pelo `202` e substitua o UUID abaixo pelo valor recebido.

```sh
curl -i http://127.0.0.1:5082/resultados/c5ddee1f-c9d0-4bf9-b10b-dfd730eac377
```

Para as notas do exemplo, o corpo de uma resposta `200` tem este formato.

```json
{
  "solicitacaoId": "c5ddee1f-c9d0-4bf9-b10b-dfd730eac377",
  "media": 7,
  "situacao": "Aprovado"
}
```

## Dev Container no VS Code

Com o Docker Desktop em execução, abra a raiz do repositório no VS Code e escolha **Dev Containers: Reopen in Container**. O [Dev Container](.devcontainer/devcontainer.json) usa a [imagem .NET 10](https://github.com/robertishimurasousa/dev-environments) com Node.js 24 e inicia uma instância própria do RabbitMQ. O [Compose de desenvolvimento](.devcontainer/compose.yaml) reutiliza a configuração do broker e mantém os dados separados do Compose de entrega.

Na primeira abertura, o [script de inicialização](.devcontainer/initialize.sh) usa `openssl` no host para gerar uma senha no `.env` se o arquivo ainda não existir. Se já houver um `.env`, confira se `RABBITMQ_DEFAULT_PASS` está preenchida. O [script de preparação](.devcontainer/setup.sh) instala a biblioteca padrão do Python e restaura os pacotes do NuGet e as dependências dos testes do frontend.

No terminal do container, inicie a aplicação na raiz do projeto.

```sh
bash .devcontainer/run.sh
```

O comando compila a solução, provisiona a fila e inicia o consumidor, o produtor e o frontend. Abra o [frontend](http://127.0.0.1:5080), o [Scalar do produtor](http://127.0.0.1:5081/scalar/v1), o [Scalar do consumidor](http://127.0.0.1:5082/scalar/v1) ou o [painel do RabbitMQ](http://127.0.0.1:15672). Se uma porta estiver ocupada, consulte a aba **Ports** do VS Code. Use **Ctrl+C** para encerrar as três aplicações.

Com os serviços ativos, valide as APIs em outro terminal do container.

```sh
python3 tests/smoke-openapi.py --produtor http://127.0.0.1:5081 --consumidor http://127.0.0.1:5082
```

Para os testes de navegador, instale o WebKit uma vez por container e execute a suíte.

```sh
npm --prefix tests/frontend exec -- playwright install --with-deps webkit
npm --prefix tests/frontend test
```

Use **Dev Containers: Rebuild Container** para buscar uma nova versão de `dev-dotnet:latest`. Os testes que controlam o Docker Compose usam o ambiente de entrega e rodam no host, conforme a seção de [validação](#validação).

## Execução no Docker Compose

### Pré-requisitos

- Docker Desktop com Docker Compose.
- `openssl` para gerar a credencial local.
- SDK .NET 10, conforme [`global.json`](global.json), para compilar fora dos contêineres.

Na raiz do repositório, crie um `.env` local caso ainda não exista. O [`.env.example`](.env.example) documenta os nomes das variáveis.

```sh
if [ ! -f .env ]; then
  (umask 077; printf 'RABBITMQ_DEFAULT_USER=fiap\nRABBITMQ_DEFAULT_PASS=%s\n' "$(openssl rand -hex 24)" > .env)
fi
docker compose config --quiet
docker compose up -d --build --wait
docker compose ps
```

| Serviço | Endereço padrão | Variável de porta |
| --- | --- | --- |
| Frontend | <http://127.0.0.1:5080> | `FASE4_FRONTEND_PORTA` |
| API produtora | <http://127.0.0.1:5081/health> | `FASE4_PRODUTOR_PORTA` |
| API consumidora | <http://127.0.0.1:5082/health> | `FASE4_CONSUMIDOR_PORTA` |
| Painel RabbitMQ | <http://127.0.0.1:15672> | `FASE4_RABBITMQ_PAINEL_PORTA` |
| RabbitMQ (AMQP) | `127.0.0.1:5672` | `FASE4_RABBITMQ_AMQP_PORTA` |

As portas do Compose são publicadas em loopback. Para mudar uma delas, defina a variável correspondente no `.env`. Use as credenciais desse arquivo para entrar no painel. O produtor espera até 5 segundos pela confirmação do RabbitMQ. Você pode ajustar o prazo entre 1 e 30 segundos com `FASE4_PRAZO_ENVIO_SEGUNDOS`.

O endpoint `/health` informa se o processo HTTP responde. Nas APIs, `/ready` também verifica o transporte de mensagens. Use o painel do RabbitMQ para conferir as conexões `fiap-produtor` e `fiap-consumidor`. Os volumes `dados-rabbitmq` e `dados-resultados` guardam os dados do broker e o banco SQLite.

Para parar os contêineres preservando os volumes, use `docker compose stop`. Para remover os contêineres e a rede do projeto, use `docker compose down`.

### Compilar com o SDK

```sh
dotnet build Fiap.Fase4.slnx --configuration Release
```

## Execução no Kubernetes

### Preparar o Docker Desktop

Ative o Kubernetes e o armazenamento de imagens `containerd` no Docker Desktop. Verifique se o contexto `docker-desktop` tem nós prontos e uma classe de armazenamento padrão.

```sh
kubectl --context docker-desktop get nodes
kubectl --context docker-desktop get storageclass
```

O [Kustomize](k8s/kustomization.yaml) aplica os recursos no namespace `fiap-fase4`. Há um Deployment por aplicação, um StatefulSet para o RabbitMQ e um Job para criar a fila. O RabbitMQ e o consumidor têm PVCs próprios. As duas APIs e o RabbitMQ usam Services headless para descobrir os pods por DNS. O consumidor opera com uma réplica e usa SQLite no volume `dados-resultados`.

### Construir e implantar

Execute da raiz do repositório.

```sh
docker --context desktop-linux build --build-arg PROJETO=Produtor.Api -t fiap-fase4-produtor:k8s .
docker --context desktop-linux build --build-arg PROJETO=Consumidor.Api -t fiap-fase4-consumidor:k8s .
docker --context desktop-linux build --build-arg PROJETO=Frontend -t fiap-fase4-frontend:k8s .
kubectl --context docker-desktop apply -f k8s/namespace.yaml
```

No primeiro uso, crie o Secret `rabbitmq-credenciais` no namespace. As subidas seguintes usam a credencial já cadastrada. O Kubernetes lê `RabbitMq__User` e `RabbitMq__Pass` do Secret. O manifesto do broker entrega esses valores ao contêiner como `RABBITMQ_DEFAULT_USER` e `RABBITMQ_DEFAULT_PASS`.

```sh
(
  set -e
  credenciais=$(kubectl --context docker-desktop -n fiap-fase4 get secret rabbitmq-credenciais --ignore-not-found -o name)
  if [ -z "$credenciais" ]; then
    senha=$(openssl rand -hex 24)
    printf 'RabbitMq__User=fiap\nRabbitMq__Pass=%s\n' "$senha" |
      kubectl --context docker-desktop -n fiap-fase4 create secret generic rabbitmq-credenciais --from-env-file=/dev/stdin
  fi
)
kubectl --context docker-desktop apply --dry-run=server -k k8s
kubectl --context docker-desktop apply -k k8s
kubectl --context docker-desktop -n fiap-fase4 wait --for=condition=complete job/topologia --timeout=300s
kubectl --context docker-desktop -n fiap-fase4 rollout status deployment --timeout=120s
kubectl --context docker-desktop -n fiap-fase4 get pods,deployments,pvc
```

Para reconstruir uma imagem, use a nova tag no comando de build e em `k8s/kustomization.yaml`. Se a imagem do consumidor ou a configuração de conexão do Job mudar, recrie o Job `topologia` ao reaplicar os manifestos.

### Implantar com as imagens do Docker Hub

O [overlay `k8s-dockerhub`](k8s-dockerhub/kustomization.yaml) usa as três tags de uma mesma revisão publicada pela Action. O Job `topologia` usa a imagem do consumidor. A Action atualiza as três tags juntas na `main` depois de publicar todas as imagens no Docker Hub.

Na primeira implantação, execute `kubectl --context docker-desktop apply -f k8s/namespace.yaml` e crie o Secret `rabbitmq-credenciais` conforme a seção anterior. Use o Secret existente nas implantações seguintes.

Na aplicação manual, recrie o Job ao trocar as imagens locais pelas do Docker Hub ou ao atualizar a imagem do consumidor. Execute `kubectl --context docker-desktop -n fiap-fase4 delete job topologia --ignore-not-found` antes de aplicar o overlay.

```sh
kubectl --context docker-desktop apply -k k8s-dockerhub
kubectl --context docker-desktop -n fiap-fase4 wait --for=condition=complete job/topologia --timeout=300s
kubectl --context docker-desktop -n fiap-fase4 rollout status deployment --timeout=120s
```

Com o Ingress já configurado, abra [o frontend](https://fiap-5nett-fase4.local.br) e envie duas notas para testar a consulta do resultado. Para preparar o acesso pela primeira vez, siga a seção [Acessar o frontend por Ingress](#acessar-o-frontend-por-ingress).

### Acessar a tela e o painel

Mantenha um encaminhamento por terminal.

```sh
kubectl --context docker-desktop -n fiap-fase4 port-forward svc/frontend 5084:8080
```

```sh
kubectl --context docker-desktop -n fiap-fase4 port-forward svc/rabbitmq 15674:15672
```

| Endereço local | Destino |
| --- | --- |
| <http://127.0.0.1:5084> | Porta `8080` do pod do frontend |
| <http://127.0.0.1:15674> | Porta `15672` do painel RabbitMQ |

Entre no painel com o usuário `fiap` quando usar o Secret criado no exemplo. No macOS, este comando copia a senha do Secret para colar no formulário. Faça o login antes de iniciar uma gravação.

```sh
kubectl --context docker-desktop -n fiap-fase4 get secret rabbitmq-credenciais \
  -o jsonpath='{.data.RabbitMq__Pass}' | base64 -d | pbcopy
```

Se um endereço parar de responder, confira se o pod está pronto e abra novamente o `port-forward`. Se o painel mostrar `Not_Authorized`, confirme a porta e use a credencial do ambiente correspondente. A porta `15674` usa o Secret do Kubernetes e a `15672` usa o `.env` do Compose.

Para acompanhar os workloads no Rider ou no VS Code, selecione o contexto `docker-desktop` e o namespace `fiap-fase4`.

### Acessar o frontend por Ingress

Com os serviços da aplicação prontos, acesse o frontend em <https://fiap-5nett-fase4.local.br>. O Local Proxy termina o TLS com o certificado `*.local.br` do mkcert, e o Ingress `frontend-local` encaminha as requisições para o Service `frontend`.

Execute a partir da raiz do repositório, com o Docker Desktop em modo Kind, o nó `desktop-worker` disponível e o Local Proxy ativo com DNS `*.local.br` para `127.0.0.1`.

```sh
kubectl --context docker-desktop apply -k k8s/ingress
kubectl --context docker-desktop -n fiap-fase4 rollout status deployment/ingress-local --timeout=120s
docker --context desktop-linux compose \
  -f k8s/ingress/acesso-local.yaml -f k8s/ingress/acesso-https.yaml up -d --wait
curl -fsS https://fiap-5nett-fase4.local.br/health
```

O contêiner de acesso recebe as requisições do Local Proxy pela rede `local-proxy` e as encaminha pela rede `kind` à porta `18086` do nó. O Kubernetes reconhece os hosts `fiap-5nett-fase4.local.br` e `localhost`. Para usar apenas <http://localhost:5086>, inicie o Compose com `-f k8s/ingress/acesso-local.yaml`.

### Acessar o painel do RabbitMQ por HTTPS

O mesmo controlador de Ingress local disponibiliza o [painel do RabbitMQ](https://rabbitmq-fiap-fase4.local.br). Os comandos da seção anterior configuram os dois endereços HTTPS. O host do painel usa o certificado local `*.local.br` e encaminha as requisições à porta de gerenciamento `15672` do Service `rabbitmq`. Os serviços .NET continuam usando a porta AMQP `5672` dentro do cluster.

Entre com as credenciais do Secret `rabbitmq-credenciais` no namespace `fiap-fase4`, conforme [Acessar a tela e o painel](#acessar-a-tela-e-o-painel). O encaminhamento na porta `15674` também pode ser usado quando o Local Proxy estiver desligado.

### Acessar o Argo CD local por HTTPS

Com o Argo CD instalado no namespace `argocd`, o [Ingress local do Argo CD](k8s/argocd/ingress.yaml) publica o painel em <https://argocd.local.br>. O gateway Traefik do Local Proxy na porta `443` oferece o TLS com o certificado `*.local.br` do mkcert. O contêiner de encaminhamento na rede `local-proxy` repassa as requisições ao Ingress do Kubernetes pela rede `kind`. Dentro dessa rede, o Argo CD atende por HTTP.

Com o Local Proxy ativo e o DNS `*.local.br` resolvendo para `127.0.0.1`, execute da raiz do repositório.

```sh
kubectl --context docker-desktop apply -k k8s/argocd
kubectl --context docker-desktop -n argocd patch configmap argocd-cm \
  --type=merge -p '{"data":{"url":"https://argocd.local.br"}}'
kubectl --context docker-desktop -n argocd patch configmap argocd-cmd-params-cm \
  --type=merge -p '{"data":{"server.insecure":"true"}}'
kubectl --context docker-desktop -n argocd rollout restart deployment/argocd-server
kubectl --context docker-desktop -n argocd rollout status deployment/argocd-server --timeout=120s
kubectl --context docker-desktop -n argocd rollout status deployment/argocd-ingress-local --timeout=120s
docker --context desktop-linux compose -f k8s/argocd/acesso-local.yaml up -d --wait
curl -fsS https://argocd.local.br/api/version
```

### Atualizar o Kubernetes pelo Argo CD

O [manifesto da aplicação `fiap-fase4`](k8s/argocd/fiap-fase4-application.yaml) configura o Argo CD para acompanhar a `main`, usar o caminho `k8s-dockerhub` e implantar no namespace `fiap-fase4` do próprio cluster. Aplique-o após instalar o Argo CD e preparar o Secret `rabbitmq-credenciais`.

```sh
kubectl --context docker-desktop apply -f k8s/argocd/fiap-fase4-application.yaml
```

Com o Auto Sync ativado, um novo commit com as três tags aciona a sincronização. A opção `ApplyOutOfSyncOnly` limita a aplicação aos recursos que mudaram. Quando muda a imagem do consumidor, o Argo CD recria o Job `topologia` para aplicar o novo template. O Job é o único recurso marcado para recriação forçada.

O commit automático da Action usa o `GITHUB_TOKEN` com acesso de escrita apenas no job de promoção. A branch `main` precisa permitir esse push. O uso desse token evita que o commit de promoção dispare outra publicação. Confira no painel do Argo CD se a aplicação chega a **Synced** e **Healthy** e valide o resultado no [frontend](https://fiap-5nett-fase4.local.br).

### Monitorar os serviços .NET no New Relic

A instrumentação APM é opcional e aplicada separadamente no cluster local. O [manifesto](k8s/newrelic/instrumentation.yaml) cria um recurso `Instrumentation` no namespace `newrelic`. O operador seleciona os novos pods do namespace `fiap-fase4` com os labels `app=produtor`, `app=consumidor` ou `app=frontend` e usa esses valores como nomes das aplicações no APM.

#### Preparar o operador

1. Deixe os três Deployments da Fase 4 prontos no contexto `docker-desktop`. Use a [implantação local](#construir-e-implantar) ou o [overlay do Docker Hub](#implantar-com-as-imagens-do-docker-hub).
2. Na sua conta New Relic, abra **Integrations & Agents → Kubernetes** e siga a instalação por Helm. Use o namespace `newrelic`, escolha um nome para identificar o cluster e habilite **APM auto-instrumentation**. Se já usa o chart `nri-bundle`, verifique se `k8s-agents-operator.enabled=true` está configurado na instalação existente. [Instalação do operador](https://docs.newrelic.com/docs/kubernetes-pixie/kubernetes-integration/installation/k8s-agent-operator/)
3. Use a chave de ingestão da sua conta na instalação do operador e mantenha o valor no Secret gerenciado pela instalação local. O manifesto aproveita essa chave por meio do operador. Mantenha também qualquer arquivo de valores do Helm com a chave fora do Git.

Confirme que o Deployment do operador está pronto e que a CRD foi registrada.

```sh
kubectl --context docker-desktop -n newrelic get deployment \
  -l app.kubernetes.io/name=k8s-agents-operator
kubectl --context docker-desktop get crd instrumentations.newrelic.com
```

#### Aplicar e recriar os pods

A partir da raiz do repositório, valide e aplique o manifesto. Reinicie os Deployments para que o operador injete o agente .NET na criação dos novos pods.

```sh
kubectl --context docker-desktop apply --dry-run=server -f k8s/newrelic/instrumentation.yaml
kubectl --context docker-desktop apply -f k8s/newrelic/instrumentation.yaml
kubectl --context docker-desktop -n fiap-fase4 rollout restart \
  deployment/produtor deployment/consumidor deployment/frontend
kubectl --context docker-desktop -n fiap-fase4 rollout status \
  deployment/produtor deployment/consumidor deployment/frontend --timeout=180s
kubectl --context docker-desktop -n fiap-fase4 get pods \
  -l 'app in (produtor,consumidor,frontend)' \
  -o 'custom-columns=POD:.metadata.name,AGENTE:.spec.initContainers[*].name,SAIDA:.status.initContainerStatuses[*].state.terminated.exitCode,PRONTO:.status.containerStatuses[*].ready'
```

Cada pod deve estar pronto e ter um init container `nri-dotnet--<serviço>` terminado com código `0`. O agente .NET espera apenas o hostname em `NEW_RELIC_HOST`. O exemplo usa `collector.newrelic.com`, sem o prefixo `https://`. [Configuração do agente .NET](https://docs.newrelic.com/docs/apm/agents/net-agent/configuration/net-agent-configuration/)

#### Validar as transações

1. Abra o [frontend por Ingress](#acessar-o-frontend-por-ingress) ou [via port-forward](#acessar-a-tela-e-o-painel). Envie as notas fictícias **6** e **8**. Confirme a média **7** e a situação **Aprovado**. Guarde o ID retornado.
2. Na mesma conta usada para instalar o operador, abra **APM & Services → Transactions** para `produtor`, `consumidor` e `frontend`. Aguarde alguns minutos para a ingestão e use uma janela que inclua o horário do teste.
3. No **Query Builder**, execute a consulta abaixo para localizar os eventos dos três serviços. Compare o ID nas rotas de consulta do frontend e do consumidor com o ID retornado no envio.

```sql
FROM Transaction SELECT count(*)
WHERE appName IN ('produtor', 'consumidor', 'frontend')
FACET appName, name
SINCE 30 minutes ago
LIMIT 50
```

| Serviço | Transações esperadas para o teste |
| --- | --- |
| Produtor | `/solicitacoes` |
| Consumidor | `/resultados/{id}` |
| Frontend | `/api/solicitacoes` e `/api/resultados/{id}` |

## Imagens no Docker Hub

O workflow [Imagens no Docker Hub](.github/workflows/dockerhub.yml) constrói os três projetos para `linux/amd64` e `linux/arm64`. O destino é [`robertsousa/fiap-pos-tech-5nett-fase4`](https://hub.docker.com/r/robertsousa/fiap-pos-tech-5nett-fase4/tags).

| Projeto | Tag publicada | Comando do contêiner |
| --- | --- | --- |
| `Produtor.Api` | `produtor-<sha>` | `Produtor.Api.dll` |
| `Consumidor.Api` | `consumidor-<sha>` | `Consumidor.Api.dll` |
| `Frontend` | `frontend-<sha>` | `Frontend.dll` |

Pull requests para `main` validam o fluxo no Compose. Após mudanças no código, na configuração de build ou nos testes de integração, um push para `main` executa a validação e publica as imagens se os testes passarem. Na aba **Actions**, também é possível abrir **Imagens no Docker Hub** e usar **Run workflow** na `main`.

A publicação usa os secrets `DOCKER_USER` e `DOCKER_TOKEN` do GitHub. O token precisa ter permissão de escrita no repositório do Docker Hub. Depois que os três jobs de publicação passarem, use o SHA completo daquela execução para baixar as imagens da mesma revisão.

```sh
REVISAO=sha-completo-da-execucao
docker pull "robertsousa/fiap-pos-tech-5nett-fase4:frontend-${REVISAO}"
```

As imagens usam `dotnet` como ponto de entrada. O Compose e os manifestos do Kubernetes passam a DLL indicada na tabela e configuram as dependências de cada serviço. Para reproduzir a atividade localmente com o código do checkout, siga os passos de build nas seções anteriores.

## Validação

### Roteiro de ponta a ponta

Use uma fila `processar-resultados` vazia e abra a tela e o painel do mesmo ambiente. No painel, a aba **Queues and Streams** mostra quantas mensagens estão disponíveis em **Ready** e quantas aguardam confirmação em **Unacked**.

1. Pause o consumidor. No Compose, execute `docker compose stop consumidor`. No Kubernetes, reduza o Deployment a zero e confirme que o pod saiu.

   ```sh
   kubectl --context docker-desktop -n fiap-fase4 scale deployment/consumidor --replicas=0
   kubectl --context docker-desktop -n fiap-fase4 get pods -l app=consumidor
   ```

2. Envie as notas **6** e **8** pelo frontend. Na aba de rede do navegador, confira o `202` de `POST /api/solicitacoes`. Guarde o ID da tela e confirme **Consulta indisponível**.
3. No RabbitMQ, confira **`Ready = 1`** em `processar-resultados`.
4. Religue o consumidor. No Compose, execute `docker compose start consumidor`. No Kubernetes, volte a uma réplica e aguarde o rollout.

   ```sh
   kubectl --context docker-desktop -n fiap-fase4 scale deployment/consumidor --replicas=1
   kubectl --context docker-desktop -n fiap-fase4 rollout status deployment/consumidor --timeout=120s
   ```

5. Clique em **Consultar novamente**. Confira o **mesmo ID**, a média **7** e a situação **Aprovado**. Volte ao painel e confirme `Ready = 0` e `Unacked = 0`.
6. Mostre a confirmação de envio e a gravação do resultado nos logs das duas APIs. No Compose, use `docker compose logs produtor consumidor`. No Kubernetes, use os comandos abaixo.

   ```sh
   kubectl --context docker-desktop -n fiap-fase4 logs deployment/produtor
   kubectl --context docker-desktop -n fiap-fase4 logs deployment/consumidor
   ```

### Verificações automatizadas

Com o Compose em execução, o smoke checa as sondas HTTP, a página inicial, o RabbitMQ e seu painel. O teste de mensageria verifica a prontidão, as conexões e a fila durável.

```sh
sh tests/smoke-compose.sh
python3 tests/smoke-mensageria.py
```

Use um projeto Compose isolado para os testes que param serviços, reenfileiram mensagens ou recriam o consumidor. Com o `.env` já configurado, o exemplo abaixo usa portas alternativas. Escolha portas livres se as do exemplo estiverem ocupadas.

```sh
(
  set -e
  export COMPOSE_PROJECT_NAME="fiap-fase4-teste-$$"
  export FASE4_FRONTEND_PORTA=15080 FASE4_PRODUTOR_PORTA=15081 FASE4_CONSUMIDOR_PORTA=15082
  export FASE4_RABBITMQ_AMQP_PORTA=15673 FASE4_RABBITMQ_PAINEL_PORTA=15675
  trap 'docker compose down --volumes' EXIT

  docker compose up -d --build --wait
  python3 tests/smoke-mensageria.py --consumidor
  docker compose stop consumidor
  python3 tests/smoke-mensageria.py --produtor
  docker compose start consumidor
)
```

O teste do consumidor verifica a consulta, os limites das notas, a precisão decimal, as reentregas e a persistência ao recriar o contêiner. O teste do produtor confere os aceites, as respostas a entradas inválidas e a correlação entre os IDs devolvidos pela API e os dados na fila.

Para simular uma queda do RabbitMQ em um Compose de teste, use os modos de indisponibilidade.

```sh
docker compose stop rabbitmq
python3 tests/smoke-mensageria.py --broker-indisponivel
python3 tests/smoke-mensageria.py --produtor --broker-indisponivel
docker compose up -d --wait rabbitmq
python3 tests/smoke-mensageria.py
```

A suíte de navegador usa Node.js, npm e Playwright com WebKit. Há testes do envio real, de validação por teclado, de precisão decimal e da recuperação da consulta.

```sh
npm --prefix tests/frontend ci
npm --prefix tests/frontend exec -- playwright install webkit
FASE4_FRONTEND_URL="http://$(docker compose port frontend 8080)" npm --prefix tests/frontend test
```

Para testar o frontend pelo Ingress HTTPS, use `FASE4_FRONTEND_URL=https://fiap-5nett-fase4.local.br`. Com a porta local do Ingress, use `FASE4_FRONTEND_URL=http://localhost:5086`. No port-forward, defina `FASE4_FRONTEND_URL=http://127.0.0.1:5084` enquanto o encaminhamento estiver aberto. Aguarde o consumidor estar pronto antes de testar.

## Demonstração em vídeo

- [Assistir à demonstração da Fase 4 no YouTube](https://www.youtube.com/watch?v=NizISGT8JdA)
- [Abrir ou baixar o PDF de entrega](docs/entrega/FIAP-5NETT-Fase4-Entrega.pdf)

A demonstração acadêmica acompanha o envio pelo produtor, a mensagem aguardando no RabbitMQ e o processamento pelo consumidor no Kubernetes local. O [roteiro de ponta a ponta](#roteiro-de-ponta-a-ponta) descreve como repetir o fluxo e conferir o mesmo ID no resultado e nos logs.

O PDF reúne o acesso ao vídeo e ao código, o diagrama da arquitetura e as evidências do ensaio no Kubernetes e da validação automatizada.

## Segurança e licença

Use notas fictícias e mantenha o painel administrativo em acesso local. O projeto tem uma [política de segurança](SECURITY.md) com instruções para relatos privados.

O código e a documentação originais deste repositório estão sob a [licença MIT](LICENSE.md). As dependências e os materiais institucionais da FIAP seguem suas próprias condições.
