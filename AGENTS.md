# Desenvolvimento da Fase 4

Use o Dev Container para compilar e testar a solução. A partir da raiz do repositório no host, execute os comandos abaixo.

```sh
devcontainer up --workspace-folder .
devcontainer exec --workspace-folder . dotnet build Fiap.Fase4.slnx -c Release --no-restore -warnaserror
devcontainer exec --workspace-folder . python3 -B -m unittest discover -s tests -p 'test_promover_dockerhub.py'
```

Dentro do container, execute `bash .devcontainer/run.sh` para iniciar o fluxo com o RabbitMQ de desenvolvimento. Consulte a seção [Dev Container no VS Code](README.md#dev-container-no-vs-code) para testar OpenAPI e WebKit.

Use o host para os testes que controlam o Compose de entrega. O ambiente de desenvolvimento não monta o socket do Docker. Preserve o `.env` local e mantenha as credenciais fora do Git e dos logs.
