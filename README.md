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
| RabbitMQ | Mantém a fila durável de cada ambiente e entrega as mensagens quando o consumidor está disponível. |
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

## RabbitMQ compartilhado

O Kubernetes, o Dev Container e o Compose usam o vhost `fiap-fase4` no RabbitMQ do namespace `rabbitmq`. Cada ambiente tem uma fila durável própria porque os resultados ficam em bancos SQLite diferentes.

| Ambiente | AMQP | Fila |
| --- | --- | --- |
| Kubernetes | `rabbitmq.rabbitmq.svc.cluster.local:5672` | `processar-resultados-k8s` |
| Dev Container | `host.docker.internal:5672` | `processar-resultados-dev` |
| Docker Compose | `host.docker.internal:5672` | `processar-resultados-compose` |

Na aba **Connections** do RabbitMQ, o sufixo identifica o ambiente. A conexão de topologia dura apenas enquanto a aplicação declara a fila.

| Ambiente | Produtor | Consumidor | Topologia |
| --- | --- | --- | --- |
| Kubernetes | `fiap-produtor-k8s` | `fiap-consumidor-k8s` | `fiap-topologia-k8s` |
| Dev Container | `fiap-produtor-dev` | `fiap-consumidor-dev` | `fiap-topologia-dev` |
| Docker Compose | `fiap-produtor-compose` | `fiap-consumidor-compose` | `fiap-topologia-compose` |

Na aba **Queues and Streams**, cada instância do produtor abre uma fila interna exclusiva do MassTransit chamada `fiap-produtor-bus-{ambiente}-{id}`. O valor de `Mensageria:Ambiente` é `k8s`, `compose` ou `dev`. O ID tem oito caracteres hexadecimais e muda a cada início do processo. Durante uma atualização, duas filas como `fiap-produtor-bus-k8s-a8f32c91` e `fiap-produtor-bus-k8s-61bace30` podem coexistir. A fila interna desaparece quando a conexão termina. As solicitações continuam na fila durável `processar-resultados-{ambiente}`.

No host, com o contexto `docker-desktop`, o pod `rabbitmq-server-0` pronto e acesso via `kubectl exec`, execute uma vez na raiz do projeto. São necessários Bash, Python 3 e OpenSSL.

```sh
bash scripts/preparar-rabbitmq.sh
```

O script cria o namespace da aplicação, o Secret `rabbitmq-credenciais`, o vhost e o usuário `fiap-fase4` com permissões nesse vhost. As execuções seguintes reutilizam o Secret e regeneram o arquivo local `.env.rabbitmq` com permissão 600. Mantenha esse arquivo fora do Git e evite imprimir a configuração expandida do Compose.

Para os contêineres Docker, mantenha o Local Proxy ativo com o encaminhamento TCP da porta 5672 para o NodePort 30672. Para executar sem cluster, siga a [opção com broker local](#compose-com-broker-local).

## Dev Container no VS Code

Depois de preparar o RabbitMQ no host, abra a raiz do repositório no VS Code e escolha **Dev Containers: Reopen in Container**. Use **Rebuild Container** se já usava a configuração anterior. O [Dev Container](.devcontainer/devcontainer.json) usa a imagem .NET 10 com Node.js 24. O [Compose de desenvolvimento](.devcontainer/compose.yaml) agrupa `dev-fiap-pos-tech-5nett-fase4` em `fiap` no Docker Desktop. Fechar o VS Code mantém o contêiner ativo. Para parar apenas esta fase, execute `docker stop dev-fiap-pos-tech-5nett-fase4` no host. O [script de preparação](.devcontainer/setup.sh) restaura as dependências. O script de execução carrega `.env.rabbitmq` a cada início.

No terminal do container, inicie a aplicação na raiz do projeto.

```sh
bash .devcontainer/run.sh
```

O comando compila a solução, provisiona a fila e inicia o consumidor, o produtor e o frontend. Abra o [frontend](http://127.0.0.1:5080), o [Scalar do produtor](http://127.0.0.1:5081/scalar/v1), o [Scalar do consumidor](http://127.0.0.1:5082/scalar/v1) ou o [painel do RabbitMQ](https://rabbitmq.local.br). Se uma porta estiver ocupada, consulte a aba **Ports** do VS Code. Use **Ctrl+C** para encerrar as três aplicações.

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

Com o Docker Desktop e o [RabbitMQ compartilhado](#rabbitmq-compartilhado) preparados, execute na raiz do repositório. Se o VS Code já encaminha as portas 5080 a 5082, use outras portas, por exemplo `export FASE4_FRONTEND_PORTA=15080 FASE4_PRODUTOR_PORTA=15081 FASE4_CONSUMIDOR_PORTA=15082`.

```sh
docker compose config --quiet
docker compose up -d --build --wait
docker compose ps
```

| Serviço | Endereço padrão | Variável de porta |
| --- | --- | --- |
| Frontend | <http://127.0.0.1:5080> | `FASE4_FRONTEND_PORTA` |
| API produtora | <http://127.0.0.1:5081/health> | `FASE4_PRODUTOR_PORTA` |
| API consumidora | <http://127.0.0.1:5082/health> | `FASE4_CONSUMIDOR_PORTA` |

O Compose publica as portas em loopback. Para alterar uma porta, defina a variável correspondente no `.env`. O produtor espera até 5 segundos pela confirmação do RabbitMQ. Ajuste o prazo entre 1 e 30 segundos com `FASE4_PRAZO_ENVIO_SEGUNDOS`.

O endpoint `/health` verifica o processo HTTP. Nas APIs, `/ready` também verifica o transporte. O volume `dados-resultados` guarda o SQLite. Use `docker compose stop` para parar ou `docker compose down` para remover os contêineres e a rede preservando os volumes.

### Compose com broker local

Para avaliação sem Kubernetes e para os testes de falha, abra outro terminal e execute os comandos abaixo. O [arquivo adicional](compose.local.yaml) inicia um RabbitMQ isolado, usa a fila `processar-resultados-compose` no vhost `/` e guarda os dados em `dados-rabbitmq`. O script cria o `.env` somente se ele não existir. Confira as variáveis em [`.env.example`](.env.example).

```sh
sh scripts/preparar-compose-local.sh
export COMPOSE_FILE=compose.yaml:compose.local.yaml
export COMPOSE_PROJECT_NAME=fiap-fase4-local
docker compose up -d --build --wait
```

Use as credenciais do `.env` no [painel local](http://127.0.0.1:15672). A porta AMQP local é 15673. Ajuste `FASE4_RABBITMQ_PAINEL_PORTA` e `FASE4_RABBITMQ_AMQP_PORTA` se necessário. Execute `docker compose down` no mesmo terminal para encerrar.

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

O [Kustomize](k8s/kustomization.yaml) aplica um Deployment por aplicação e um Job para declarar a fila no [RabbitMQ compartilhado](#rabbitmq-compartilhado). O consumidor opera com uma réplica e usa SQLite no PVC `dados-resultados`.

### Construir e implantar

Execute da raiz do repositório.

```sh
docker --context desktop-linux build --build-arg PROJETO=Produtor.Api -t fiap-fase4-produtor:k8s .
docker --context desktop-linux build --build-arg PROJETO=Consumidor.Api -t fiap-fase4-consumidor:k8s .
docker --context desktop-linux build --build-arg PROJETO=Frontend -t fiap-fase4-frontend:k8s .
bash scripts/preparar-rabbitmq.sh

kubectl --context docker-desktop apply --dry-run=server -k k8s
kubectl --context docker-desktop apply -k k8s
kubectl --context docker-desktop -n fiap-fase4 wait --for=condition=complete job/topologia --timeout=300s
kubectl --context docker-desktop -n fiap-fase4 rollout status deployment --timeout=120s
kubectl --context docker-desktop -n fiap-fase4 get pods,deployments,pvc
```

Para reconstruir uma imagem, use a nova tag no comando de build e em `k8s/kustomization.yaml`. Se a imagem do consumidor ou a configuração de conexão do Job mudar, recrie o Job `topologia` ao reaplicar os manifestos.

### Implantar com as imagens do Docker Hub

O [overlay `k8s-dockerhub`](k8s-dockerhub/kustomization.yaml) acompanha as três imagens publicadas pela Action. Ele usa os operadores de mensageria, Gateway e monitoramento da infraestrutura local. A base `k8s/` e o Compose continuam com o provisionamento por Job ou serviço para ambientes sem esses operadores.

Antes da primeira sincronização, prepare o namespace e as credenciais no Mac. Os comandos abaixo pressupõem o checkout de `local-infra` ao lado deste projeto e um administrador da infraestrutura local.

```sh
bash scripts/preparar-rabbitmq.sh --operator
../local-infra/scripts/rabbitmq-namespace.sh grant fiap-fase4
```

O script reutiliza o Secret `rabbitmq-credenciais` das aplicações e prepara `rabbitmq-topology` com as chaves esperadas pelo operador. Em um ambiente novo, gera uma senha local. Para adotar um vhost existente, o script concede acesso à conta do operador somente sobre `processar-resultados-k8s` se a conta ainda não tiver permissões nesse vhost. Se já existe o usuário no broker sem o Secret, restaure a credencial original antes de prosseguir. Para restaurar um backup SOPS com a chave age já instalada no cluster, crie o namespace, aplique o SopsSecret privado com `kubectl --context docker-desktop apply -f` seguido do caminho do backup e aguarde o Secret. Repita o script após rotações. Mantenha backups e senhas fora do repositório. A autorização do namespace deve ser refeita se o recurso RabbitmqCluster for recriado.

A [topologia](k8s-dockerhub/rabbitmq.yaml) mantém o vhost e o usuário `fiap-fase4`, a fila classic durável `processar-resultados-k8s`, o exchange fanout e o binding com chave vazia. O MassTransit ainda declara recursos transitórios e precisa de permissão para configurar o próprio vhost. A fila e o vhost têm retenção. Proteja o PVC `dados-resultados` e faça backup do SQLite antes de remover a aplicação. Não exclua o namespace para atualizar a topologia.

Use o Argo CD ou, para uma instalação manual, execute os comandos abaixo.

```sh
kubectl --context docker-desktop apply -k k8s-dockerhub
kubectl --context docker-desktop -n fiap-fase4 wait --for=condition=Ready --timeout=180s \
  vhost.rabbitmq.com/fiap-fase4 user.rabbitmq.com/fiap-fase4 permission.rabbitmq.com/fiap-fase4 \
  queue.rabbitmq.com/processar-resultados-k8s exchange.rabbitmq.com/processar-resultados-k8s binding.rabbitmq.com/processar-resultados-k8s
kubectl --context docker-desktop -n fiap-fase4 rollout status deployment --timeout=120s
```

Na implantação manual, use o encaminhamento abaixo. Para acesso por domínio, configure a [aplicação do Argo CD](#atualizar-o-kubernetes-pelo-argo-cd) e o [Local Proxy](#acessar-o-frontend-por-https).

### Acessar a tela e o painel

Mantenha um encaminhamento por terminal.

```sh
kubectl --context docker-desktop -n fiap-fase4 port-forward svc/frontend 5084:8080
```

```sh
kubectl --context docker-desktop -n rabbitmq port-forward svc/rabbitmq 15674:15672
```

| Endereço local | Destino |
| --- | --- |
| <http://127.0.0.1:5084> | Porta `8080` do pod do frontend |
| <http://127.0.0.1:15674> | Porta `15672` do painel RabbitMQ |

Use uma conta de gerenciamento do RabbitMQ compartilhado. O usuário da aplicação tem acesso AMQP ao vhost e não recebe acesso ao painel. Se o encaminhamento cair, confirme que o pod está pronto e reinicie o `port-forward`.

Para acompanhar os workloads no Rider ou no VS Code, selecione o contexto `docker-desktop` e o namespace `fiap-fase4`.

### Acessar o frontend por HTTPS

Abra <https://fiap-fase-4.local.br>. O [Local Proxy](https://github.com/robertishimurasousa/local-proxy) termina o TLS e encaminha o tráfego para o Traefik compartilhado em `desktop-control-plane:30080`. O overlay publica a [HTTPRoute e a permissão do Gateway](k8s-dockerhub/gateway.yaml) no namespace da aplicação, usando o listener compartilhado `web`. A rota aponta apenas para o Service `frontend` na porta 8080. O frontend chama o produtor e o consumidor pela rede interna do cluster.

No Mac, use o DNS local para `*.local.br` ou associe o domínio a `127.0.0.1` em `/etc/hosts`. Ative as rotas Kubernetes do Local Proxy e confira a publicação.

```sh
kubectl --context docker-desktop -n fiap-fase4 get svc frontend
kubectl --context docker-desktop -n fiap-fase4 describe httproute frontend
curl -fsS -D - https://fiap-fase-4.local.br/health
```

Confirme que o Service é `ClusterIP` e que a HTTPRoute apresenta `Accepted=True` e `ResolvedRefs=True`. O navegador usa `/api/solicitacoes` e `/api/resultados/{id}` no frontend. Os Services do produtor e do consumidor ficam restritos à rede do cluster.

### Acessar o painel do RabbitMQ por HTTPS

O Local Proxy publica o [painel do cluster](https://rabbitmq.local.br) pelo mesmo Gateway. Selecione o vhost `fiap-fase4`. Sem o proxy, use o [encaminhamento na porta 15674](#acessar-a-tela-e-o-painel).

### Acessar o Argo CD local por HTTPS

O [painel do Argo CD](https://argocd.local.br/applications/argocd/fiap-fase4) usa a HTTPRoute `argocd` do Gateway compartilhado em `desktop-control-plane:30080`. Com o Argo CD instalado e a rota ativa, confira a conexão com `curl -fsS https://argocd.local.br/api/version`.

### Atualizar o Kubernetes pelo Argo CD

O [projeto `fiap`](k8s/argocd/fiap-project.yaml) permite este repositório e o destino `fiap-fase4` no cluster local. No Argo CD, filtre por projeto ou pelas labels `environment=local` e `component=application`.

O [manifesto da aplicação `fiap-fase4`](k8s/argocd/fiap-fase4-application.yaml) configura o Argo CD para acompanhar a `main`, usar o caminho `k8s-dockerhub` e implantar no namespace `fiap-fase4` do próprio cluster. Aplique-o após instalar o Argo CD e concluir o [preparo do overlay](#implantar-com-as-imagens-do-docker-hub).

```sh
kubectl --context docker-desktop apply -f k8s/argocd/fiap-project.yaml
kubectl --context docker-desktop apply -f k8s/argocd/fiap-fase4-application.yaml
kubectl --context docker-desktop -n argocd get application fiap-fase4
```

O manifesto aplica patches do Kustomize para expor o frontend e usar o RabbitMQ compartilhado, inclusive nas revisões que ainda declaram um broker próprio. Ao alterar o manifesto da aplicação, reaplique-o com o comando acima. A sincronização automática acompanha o conteúdo de `k8s-dockerhub` e sua base.

Com o Auto Sync ativado, um novo commit com as três tags aciona a sincronização. A opção `ApplyOutOfSyncOnly` limita a aplicação aos recursos que mudaram.

O commit automático da Action usa o `GITHUB_TOKEN` com acesso de escrita apenas no job de promoção. A branch `main` precisa permitir esse push. O uso desse token evita que o commit de promoção dispare outra publicação. Confira no painel do Argo CD se a aplicação chega a **Synced** e **Healthy** e valide o resultado no [frontend](https://fiap-fase-4.local.br).

### Painel e alertas da aplicação

O overlay publica o [dashboard](k8s-dockerhub/monitoring/fiap-solicitacoes.json) e as [regras do Prometheus](k8s-dockerhub/monitoring/alerts.yaml) no namespace da aplicação. Abra [FIAP / Fluxo de solicitações](https://grafana.local.br/d/fiap-solicitacoes/) para consultar o Tempo. O retorno HTTP 202 registra a aceitação. O processamento assíncrono pode terminar em outra janela de tempo. As etapas se sobrepõem e o tempo total considera os traces concluídos pelo consumidor. Selecione um trace para investigar falhas. O grupo `fiap-fase4.health` acompanha indisponibilidade e reinícios.

### Acompanhar uma solicitação no Grafana Tempo

O overlay `k8s-dockerhub` habilita o OpenTelemetry nas três aplicações e envia traces por OTLP/gRPC ao serviço `tempo.monitoring.svc.cluster.local:4317`. Aplique a [configuração do Tempo e do Gateway](https://github.com/robertishimurasousa/local-infra#distributed-tracing) no cluster local. No Compose e no Dev Container a exportação fica desativada por padrão.

1. Envie uma solicitação em [FIAP Fase 4](https://fiap-fase-4.local.br). Na aba Rede do navegador, copie o cabeçalho de resposta `X-Trace-Id` do POST para `/api/solicitacoes`.
2. Abra [Grafana Explore](https://grafana.local.br/explore), selecione **Tempo** e pesquise o trace pelo identificador. A exportação em lote pode levar alguns segundos.
3. Acompanhe o Gateway, o frontend, a API produtora, as etapas `send`, `receive` e `process` do MassTransit e a gravação `INSERT resultados` no SQLite. O intervalo entre envio e recebimento inclui a espera na fila e o transporte.

Para listar os envios recentes, use TraceQL no Explore.

```traceql
{ resource.service.name = "fiap-frontend" && name = "POST /api/solicitacoes" }
```

O produtor e o consumidor registram o ID de negócio em `fiap.solicitacao.id`. Para pesquisar usando o UUID retornado no aceite, substitua o valor abaixo.

```traceql
{ span.fiap.solicitacao.id = "UUID-DA-SOLICITACAO" }
```

O contexto atravessa o RabbitMQ nos cabeçalhos da mensagem. Os spans de mensageria são gerados pelas aplicações. Cada consulta posterior do navegador ao resultado inicia outro trace HTTP.

Para validar o fluxo completo no Mac, execute o encaminhamento em um terminal e o teste em outro. O teste cria uma solicitação com notas 7 e 9, verifica a cadeia de spans e confirma a média 8.

```sh
kubectl --context docker-desktop -n monitoring port-forward svc/tempo 13200:3200
```

```sh
python3 -B tests/smoke-traces.py
```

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

1. Abra o [frontend por HTTPS](#acessar-o-frontend-por-https) ou [via port-forward](#acessar-a-tela-e-o-painel). Envie as notas fictícias **6** e **8**. Confirme a média **7** e a situação **Aprovado**. Guarde o ID retornado.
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

Use a [fila do ambiente](#rabbitmq-compartilhado) vazia e abra a tela e o painel do mesmo ambiente. No painel, a aba **Queues and Streams** mostra quantas mensagens estão disponíveis em **Ready** e quantas aguardam confirmação em **Unacked**.

1. Pause o consumidor. No Compose, execute `docker compose stop consumidor`. No Kubernetes, reduza o Deployment a zero e confirme que o pod saiu.

   ```sh
   kubectl --context docker-desktop -n fiap-fase4 scale deployment/consumidor --replicas=0
   kubectl --context docker-desktop -n fiap-fase4 get pods -l app=consumidor
   ```

2. Envie as notas **6** e **8** pelo frontend. Na aba de rede do navegador, confira o `202` de `POST /api/solicitacoes`. Guarde o ID da tela e confirme **Consulta indisponível**.
3. No RabbitMQ, confira **`Ready = 1`** na fila do ambiente.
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

Com o Compose em execução, valide as sondas HTTP e a página inicial. No cluster, o teste envia uma solicitação e confere o resultado persistido. No Compose com broker local, ele verifica as conexões e a fila pelo painel.

```sh
sh tests/smoke-compose.sh
python3 tests/smoke-mensageria.py
```

Use um projeto Compose isolado para os testes que param serviços, reenfileiram mensagens ou recriam o consumidor. Com o `.env` já configurado, o exemplo abaixo usa portas alternativas. Escolha portas livres se as do exemplo estiverem ocupadas.

```sh
(
  set -e
  export COMPOSE_FILE=compose.yaml:compose.local.yaml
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

Para simular uma queda, use o terminal do [Compose com broker local](#compose-com-broker-local) com os serviços em execução.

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

Para testar o frontend pelo Local Proxy, use `FASE4_FRONTEND_URL=https://fiap-fase-4.local.br`. No port-forward, defina `FASE4_FRONTEND_URL=http://127.0.0.1:5084` enquanto o encaminhamento estiver aberto. Aguarde o consumidor estar pronto antes de testar.

## Demonstração em vídeo

- [Assistir à demonstração da Fase 4 no YouTube](https://www.youtube.com/watch?v=NizISGT8JdA)
- [Abrir ou baixar o PDF de entrega](docs/entrega/FIAP-5NETT-Fase4-Entrega.pdf)

A demonstração acadêmica acompanha o envio pelo produtor, a mensagem aguardando no RabbitMQ e o processamento pelo consumidor no Kubernetes local. O [roteiro de ponta a ponta](#roteiro-de-ponta-a-ponta) descreve como repetir o fluxo e conferir o mesmo ID no resultado e nos logs.

O PDF reúne o acesso ao vídeo e ao código, o diagrama da arquitetura e as evidências do ensaio no Kubernetes e da validação automatizada.

## Segurança e licença

Use notas fictícias e mantenha o painel administrativo em acesso local. O projeto tem uma [política de segurança](SECURITY.md) com instruções para relatos privados.

O código e a documentação originais deste repositório estão sob a [licença MIT](LICENSE.md). As dependências e os materiais institucionais da FIAP seguem suas próprias condições.
