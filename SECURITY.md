# Política de segurança

Este repositório mantém um projeto acadêmico da FIAP 5NETT — Fase 4. As configurações do Docker Compose e do Kubernetes do Docker Desktop foram preparadas para demonstração local com dados fictícios.

## Versões acompanhadas

Os relatos são avaliados em relação à branch `main` e à revisão afetada. A manutenção segue a disponibilidade do projeto acadêmico. Commits antigos, forks e imagens reconstruídas por terceiros têm ciclos de atualização próprios.

## Como reportar uma vulnerabilidade

Use o [reporte privado de vulnerabilidade do GitHub](https://github.com/robertishimurasousa/Fiap-Pos-Tech-5NETT-Fase4/security/advisories/new). O mesmo canal está na aba **Security**, em **Report a vulnerability**. O acompanhamento acontece pelo próprio relato.

Inclua o componente e o commit afetados, as versões relevantes, o comportamento observado, o impacto e os passos mínimos verificados em um ambiente sob seu controle. Use exemplos fictícios. Envie logs e capturas com credenciais, tokens, chaves e dados pessoais removidos.

## Operação local

- No Docker, guarde a credencial do cluster no `.env.rabbitmq` e a do broker isolado no `.env`. No Kubernetes, crie o Secret no namespace do projeto e consulte-o apenas quando precisar autenticar.
- Mantenha o painel administrativo do RabbitMQ em acesso local. Faça o login antes de iniciar capturas ou gravações.
- Os endpoints de envio e consulta do exercício funcionam sem autenticação de usuário. Preserve o acesso local e use notas fictícias.
- Se uma credencial vazar, substitua-a no serviço que a aceita e atualize a configuração que a fornece às aplicações.
