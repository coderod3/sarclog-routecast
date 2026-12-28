# RouteCast

Apoio à decisão sobre risco climático em rotas rodoviárias de carga. Compara rotas e horários de partida pelo índice de risco, programa a viagem, reavalia a previsão até a saída e acompanha a execução. O motorista recebe o roteiro e os avisos no celular. Também conecta empresas com espaço livre no caminhão a empresas com carga no mesmo caminho.

.NET 10, PostgreSQL 16 com PostGIS, React e TypeScript. Rotas da HERE, previsão da Visual Crossing com reserva do Open-Meteo, avisos do INMET e pavimento da própria rota da HERE.

## Executar

```bash
(cd src/RouteCast.Web && npm ci --ignore-scripts)
scripts/dev/app.sh            # http://127.0.0.1:5187/app, com banco em .routecast-local
scripts/dev/app.sh --scheduler # o mesmo, com monitoramento e avisos automáticos
scripts/dev/app.sh --login    # credencial do gestor de teste
scripts/dev/check.sh          # testes, cobertura, Web e navegador, sem chamada externa
ROUTECAST_BROWSER=firefox scripts/dev/test-product.sh   # os mesmos roteiros no Firefox, ou em webkit (motor do Safari)
```

As chaves dos provedores ficam em `src/RouteCast.Api/appsettings.Local.json`, fora do Git.

## Configuração

Variáveis de ambiente usam `__` no lugar de `:`. A API não inicia se faltar uma obrigatória.

| Chave | Quando | Uso |
|---|---|---|
| `ConnectionStrings:DefaultConnection` | sempre | PostgreSQL |
| `Jwt:Key` | sempre | Assinatura das sessões, 32 bytes ou mais, igual em todas as instâncias |
| `HereMaps:ApiKey`, `VisualCrossing:ApiKey` | produção | Rotas, endereços e previsão |
| `Registry:BaseUrl` | produção | Endereço usado nos links enviados |
| `Registry:TermsVersion`, `Registry:PrivacyVersion` | já definidas | Versão dos textos de `src/RouteCast.Web/src/Legal.tsx` registrada no aceite |
| `Registry:Scheduler` | opcional | `true` liga as rotinas de monitoramento, avisos e limpeza. Desligado por padrão, para o banco poder hibernar |
| `Registry:ConnectionRadiusKm` | opcional | Distância máxima entre a rota e os pontos de coleta e entrega de uma conexão. O padrão é 20 |
| `Cors:Origins` | Web em outro domínio | Origens permitidas |
| `Email:Host`, `:Port`, `:Tls`, `:User`, `:Password`, `:From` | produção | Servidor SMTP de confirmações, convites e alertas. Sem ele, cadastro e convite respondem 503 |
| `Push:PublicKey`, `Push:PrivateKey` | opcional | Par de chaves VAPID das notificações no navegador. Sem elas, os avisos vão só por e-mail |
| `Stripe:SecretKey`, `Stripe:WebhookSecret` | opcional | Assinatura dos planos pagos. O webhook é `/api/registry/billing/webhook`. Sem a chave, os planos pagos não podem ser contratados |
| `Weather:Concurrency` | opcional | Consultas simultâneas à Visual Crossing. O padrão é 1, limite dos planos Free e Professional |
| `Gemini:ApiKey` ou `OpenAI:ApiKey` | opcional | Resumo por IA |
| `Quota:<Serviço>:Requests` e `:Records` | opcional | Teto diário por provedor. Aos 80%, o endereço de `Email:From` recebe um aviso |
| `Pavement:Valhalla:BaseUrl`, `:IntervalMs`, `:Concurrency` | opcional | Reserva de pavimento em servidor Valhalla próprio ou contratado. Sem endereço, fica desligada |
| `VITE_API_URL` | build da Web | Endereço da API quando ela não serve a página |
| `VITE_MAPTILER_KEY` | build da Web | Mapa-base da MapTiler. Fica visível no navegador, então deve ser restrita ao domínio no painel da MapTiler |

Em produção as migrações são aplicadas antes da publicação. `GET /health` responde 503 enquanto houver migração pendente. `scripts/dev/check-migrations.sh` valida o script. A API é publicada no Heroku pela ação manual `Deploy RouteCast API to Heroku` e a Web, na Vercel.

## Organização

| Projeto | Conteúdo |
|---|---|
| `src/RouteCast.Domain` | Regras de risco, jornada, segmentação da rota, planejamento e conexões, sem acesso externo |
| `src/RouteCast.Api` | API, banco e integrações. Um diretório por assunto: contas, frota, carga, análise, viagens, notificações, assinatura, conexões e provedores |
| `src/RouteCast.Web` | Interface em React |
| `src/RouteCast.Domain.Tests` | Testes das regras, da API sobre PostgreSQL e dos provedores simulados |
| `src/RouteCast.Demo` | Empresas e dados de teste, usados só no ambiente local |

## Decisões em relação ao TCC

- **Pavimento:** a resposta de rota da HERE descreve cada via e marca com `dirtRoad` as que não são pavimentadas, no ponto exato em que o piso muda. Não há consulta adicional. Um trecho que venha sem essa descrição é pedido à HERE Map Attributes e, se houver servidor configurado, ao Valhalla. Sem resposta, continua sem informação.
- **Restrição ao veículo:** a rota com restrição informada pela HERE mostra o risco climático e o motivo, mas não pode ser programada.
- **Mapa-base:** MapTiler, como previsto. Sem a chave, o ambiente local usa o mapa público do OpenStreetMap.
- **Regras provisórias:** a sensibilidade alta à temperatura só agrava um risco já presente. A serra é medida antes do corte em trechos de 50 km. Programar uma viagem exige via e clima completos.
- **Conexões:** a pontuação de 0 a 100 dá o mesmo peso ao desvio, ao uso do espaço e ao risco. O desvio é estimado em linha reta. Sem previsão completa, a oportunidade não é sugerida.
- **Disponibilidade:** um motorista não pode ter duas viagens no mesmo horário. Um veículo cadastrado com várias unidades aceita até essa quantidade de viagens simultâneas.
- **Avisos ao motorista:** saem 30 minutos antes de cada trecho de risco alto ou crítico, antecedência que cada empresa pode mudar de 10 a 180 minutos. Dependem de `Registry:Scheduler`. Roteiro enviado, mudança de horário e cancelamento são avisados na hora.
- **Sessão do motorista:** dura sete dias sem uso, contra 30 minutos do gestor, e o roteiro fica salvo no aparelho para abrir sem internet.
- **Assinatura:** cobrança pela Stripe, hoje em modo de teste. No ambiente local o pagamento é simulado por `RouteCast.Demo`.
- **Nomes dos trechos:** sede municipal mais próxima do início e do fim de cada trecho. A lista vem de [municipios-brasileiros](https://github.com/kelvins/municipios-brasileiros), sob licença MIT.
