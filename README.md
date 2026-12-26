# RouteCast

Apoio à decisão sobre risco climático em rotas rodoviárias de carga. Compara rotas e horários de partida pelo índice de risco, programa a viagem, reavalia a previsão até a saída e acompanha a execução.

.NET 10, PostgreSQL 16, React e TypeScript. Rotas da HERE, previsão da Visual Crossing com reserva do Open-Meteo, avisos do INMET e pavimento da HERE com reserva do Valhalla (OpenStreetMap).

## Executar

```bash
(cd src/RouteCast.Web && npm ci --ignore-scripts)
scripts/dev/app.sh            # http://127.0.0.1:5187/app, com banco em .routecast-local
scripts/dev/app.sh --scheduler # o mesmo, com monitoramento e avisos automáticos
scripts/dev/app.sh --login    # credencial do gestor de teste
scripts/dev/check.sh          # testes, cobertura, Web e navegador, sem chamada externa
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
| `Cors:Origins` | Web em outro domínio | Origens permitidas |
| `Email:Host`, `:Port`, `:Tls`, `:User`, `:Password`, `:From` | produção | Servidor SMTP de confirmações, convites e alertas. Sem ele, cadastro e convite respondem 503 |
| `Weather:Concurrency` | opcional | Consultas simultâneas à Visual Crossing. O padrão é 1, limite dos planos Free e Professional |
| `Gemini:ApiKey` ou `OpenAI:ApiKey` | opcional | Resumo por IA |
| `Quota:<Serviço>:Requests` e `:Records` | opcional | Teto diário por provedor |
| `Pavement:Valhalla:BaseUrl`, `:IntervalMs`, `:Concurrency` | opcional | Servidor de pavimento. O padrão é o público, com uma chamada por segundo |
| `VITE_API_URL` | build da Web | Endereço da API quando ela não serve a página |
| `VITE_MAPTILER_KEY` | build da Web | Mapa-base da MapTiler. Fica visível no navegador, então deve ser restrita ao domínio no painel da MapTiler |

Em produção as migrações são aplicadas antes da publicação. `GET /health` responde 503 enquanto houver migração pendente. `scripts/dev/check-migrations.sh` valida o script. A API é publicada no Heroku pela ação manual `Deploy RouteCast API to Heroku` e a Web, na Vercel.

## Organização

| Projeto | Conteúdo |
|---|---|
| `src/RouteCast.Domain` | Regras de risco, jornada, segmentação da rota e planejamento, sem acesso externo |
| `src/RouteCast.Api` | API, banco e integrações. Um diretório por assunto: contas, frota, carga, análise, viagens e provedores |
| `src/RouteCast.Web` | Interface em React |
| `src/RouteCast.Domain.Tests` | Testes das regras, da API sobre PostgreSQL e dos provedores simulados |
| `src/RouteCast.Demo` | Empresa e dados de teste, usados só no ambiente local |

## Decisões em relação ao TCC

- **Pavimento:** a fonte principal é a HERE Map Attributes. Sem resposta dela, a API consulta o Valhalla, com dados do OpenStreetMap, e registra a fonte em cada trecho. Quando o mapa não informa a superfície, o próprio Valhalla a estima pela classe da via.
- **Restrição ao veículo:** a rota com restrição informada pela HERE mostra o risco climático e o motivo, mas não pode ser programada.
- **Mapa-base:** MapTiler, como previsto. Sem a chave, o ambiente local usa o mapa público do OpenStreetMap.
- **Regras provisórias:** a sensibilidade alta à temperatura só agrava um risco já presente. A serra é medida antes do corte em trechos de 50 km. Programar uma viagem exige via e clima completos.
- **Próximos módulos:** conexões entre empresas, assinatura e notificações Web Push.
