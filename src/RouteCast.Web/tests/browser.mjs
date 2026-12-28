import * as engines from 'playwright-core'
import { mkdirSync } from 'node:fs'
import assert from 'node:assert/strict'
import { verifyCoverage } from './verify-coverage.mjs'

const scenario = process.argv[2] ?? 'full'
const base = 'http://127.0.0.1:' + (process.argv[3] ?? 5193)
const out = '../../.routecast-local/evidence/'
mkdirSync(out, { recursive: true, mode: 0o700 })
const engine = process.env.ROUTECAST_BROWSER ?? 'chromium'
const browser = await engines[engine].launch(engine === 'chromium' ? { executablePath: '/usr/bin/google-chrome', chromiumSandbox: true } : {})
const page = await browser.newPage({
  viewport: { width: 1440, height: 980 },
  locale: 'pt-BR',
  timezoneId: 'America/Sao_Paulo',
  serviceWorkers: scenario === 'driver' ? 'allow' : 'block',
})
page.setDefaultTimeout(20000)
// O WebKit do Linux trava ao consultar notificações, que dependem de um serviço da Apple.
if (engine === 'webkit') await page.addInitScript(() => { delete window.PushManager })
await page.route(
  (url) => url.hostname !== '127.0.0.1',
  (r) => r.abort(),
)

const el = (selector) => page.locator(selector)
const click = (name, exact = true) => page.getByRole('button', { name, exact }).first().click()
const open = (hash) => page.evaluate((h) => { location.hash = h }, hash)
const heading = (name) => page.getByRole('heading', { level: 1, name }).waitFor()
const errors = []
const sent = { analyze: 0, refresh: 0, places: 0 }
let report, address, headers
page.on('pageerror', (e) => errors.push(e.message))
page.on('request', (r) => {
  const name = new URL(r.url()).pathname.split('/').at(-1)
  if (name in sent) sent[name]++
})
page.on('response', async (r) => {
  if (!r.url().endsWith('/report') || !r.ok()) return
  report = await r.json()
  address = r.url()
  headers = { authorization: (await r.request().allHeaders()).authorization }
})
const login = async (user, password) => {
  await el('[name=email]').fill(user + '@routecast.invalid')
  await el('[name=password]').fill(password)
  await click('Entrar')
}
const leave = async () => {
  await open('/perfil')
  await click('Sair da conta')
  await heading('Entrar')
}
const manager = () => login('gestor', process.env.Demo__Manager)
const finished = () => el('[data-testid=results][data-waiting=false] [data-testid=coverage]').waitFor()
const fits = async (label) => {
  await page.waitForFunction(() => !document.querySelector('.loading, .stale'))
  for (const width of [1440, 1024, 768, 390, 320]) {
    await page.setViewportSize({ width, height: 950 })
    const extra = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)
    assert(extra <= 0, label + ' passa da largura ' + width + ' em ' + extra)
    if (width === 1440 || width === 390)
      await page.screenshot({ path: out + scenario + '-' + label + '-' + width + '.png', fullPage: true })
  }
  await page.setViewportSize({ width: 1440, height: 980 })
}
const pick = async (label, text) => {
  await page.getByRole('combobox', { name: label }).fill(text)
  await el('.suggest [role=option]').first().click()
}
const fill = async (from, to) => {
  await open('/planejar')
  await heading('Nova viagem')
  await pick('Origem', from)
  await pick('Destino', to)
  await el('[name=vehicleId]').selectOption({ label: 'VUC TST1A01 (2 unidades)' })
  await el('[name=driverId]').selectOption({ label: 'Ana • Teste' })
  await el('[name=cargoId]').selectOption({ label: 'Carga geral' })
  await el('[name=loadKg]').fill('400')
}

async function budget() {
  await fits('painel')
  await fill('Brasília', 'Goiânia')
  await click('Analisar viagem')
  assert.match(await el('.planner [role=alert]').innerText(), /exige previsão em [1-9][0-9]* locais/)
  assert.equal(await el('[data-testid=results]').count(), 0)
  await leave()
  await heading('Entrar')
  await fits('entrar')
  await click('Criar conta')
  await heading('Criar conta')
  await fits('conta')
  const [terms] = await Promise.all([page.waitForEvent('popup'), page.getByRole('link', { name: 'termos de uso', exact: true }).click()])
  await terms.getByRole('heading', { level: 1, name: 'Termos de uso' }).waitFor()
  await terms.close()
  await open('/privacidade')
  await heading('Política de privacidade')
  await fits('privacidade')
  await page.goto(base + '/app/reset#token=x')
  await heading('Nova senha')
}

async function gaps() {
  await fill('Rondonópolis', 'Santos')
  await click('Incluir parada')
  await pick('Passar por', 'Uberlândia')
  await fits('planejar')
  await page.evaluate(() => {
    window.blinks = []
    let seen = false
    new MutationObserver(() => {
      const all = ['.analysis', '.analysis .map', '.times', '.strip'].map((x) => !!document.querySelector(x))
      if (seen && (all.includes(false) || document.querySelector('.stale'))) window.blinks.push(all.join())
      seen ||= !all.includes(false)
    }).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ['class'] })
  })
  await click('Analisar viagem')
  await page.getByText('Continuamos tentando').waitFor({ timeout: 45000 })
  await fits('tentando')
  await el('.analysis[data-waiting=false]').waitFor({ timeout: 90000 })
  await finished()
  assert(sent.refresh > 2, 'desistiu de completar a previsão')
  assert.deepEqual(await page.evaluate(() => window.blinks), [], 'a tela piscou')
  assert.equal(sent.analyze, 1)
  assert.equal(report.progress.loaded, report.progress.total)
  assert.equal(await page.getByText(/liberação do provedor/).count(), 0)
  const levels = await el('.strip .lane').evaluateAll((all) => new Set(all.map((x) => x.className)).size)
  assert(levels > 1, 'esperava níveis diferentes no caminho')
  await el('.strip-item').nth(2).click()
  await fits('longa')

  await fill('São Paulo', 'Goiânia')
  await click('Analisar viagem')
  await finished()
  assert(report.routes.every((r) => r.blocked && r.options.every((o) => o.riskIndex != null)))
  assert.match(await el('[data-testid=restriction]').innerText(), /Na saída.*peso bruto até 5 t, em certos horários/)
  assert.equal(await el('.pin.limit').count(), 1)
  assert.equal(await page.getByRole('button', { name: 'Programar esta saída' }).count(), 0)
  await fits('restricao')
}

async function full() {
  await fits('painel-vazio')
  await fill('Brasília', 'Goiânia')
  await click('Analisar viagem')
  await finished()
  assert.deepEqual([sent.analyze, sent.refresh], [1, 0])

  const read = async (path) => {
    const response = await page.request.get(base + '/api/registry/' + path, { headers })
    assert(response.ok(), path + ' ' + response.status())
    return response.json()
  }
  const plan = address.match(/plans\/([^/]+)/)[1]
  assert.equal(report.routes.length, 3)
  const rows = await verifyCoverage(
    report,
    (route, index) => {
      const options = report.routes.find((r) => r.route === route).options
      return read('plans/' + plan + '/options/' + options.find((o) => o.index === index).id)
    },
    { requireLong: false, requireStops: false },
  )
  assert.equal(rows.length, 21)
  const options = report.routes.flatMap((r) => r.options)
  assert(options.every((o) => o.comparable && o.approvable && o.roadPercent === 100))
  assert.deepEqual(options.filter((o) => o.recommended).map((o) => o.shift), Array(3).fill('00:00:00'))
  assert.equal(await el('.cell').count(), 21)
  assert.match(await el('[data-testid=advisory]').innerText(), /Apoio à decisão/)
  assert.match(await el('[data-testid=ir]').innerText(), /IR \d/)
  assert.match(await el('[data-testid=coverage]').innerText(), /INMET vermelho/)
  await el('.strip-item').first().click()
  assert.match(await el('[data-testid=segment]').innerText(), /30 mm\/h/)
  const picks = page.getByRole('button', { name: /^Rota \d/ }).and(el('.route-pick'))
  await picks.nth(2).click()
  await finished()
  assert.deepEqual(await picks.evaluateAll((all) => all.map((x) => x.ariaPressed)), ['false', 'false', 'true'])
  assert.match(await el('[data-testid=exposure]').innerText(), /Rota 3.*% do tempo ao volante/)
  for (const o of options) assert(Math.abs(o.exposure.reduce((a, b) => a + b, 0) - o.drivingTicks) < 1000)
  await el('tbody tr').nth(1).locator('.cell').first().click()
  assert.equal(await el('tbody tr').nth(1).locator('.cell').first().getAttribute('aria-pressed'), 'true')
  await fits('resultado')

  const before = { ...sent }
  await page.reload()
  await finished()
  assert.deepEqual(sent, before)

  const answer = (url, change) => page.route(url, async (r) => {
    const response = await r.fetch()
    const body = await response.json()
    change(body)
    await r.fulfill({ response, json: body })
  }, { times: 1 })
  const visit = async () => {
    await open('/')
    await el('.board').waitFor()
    await open('/viagem/' + plan)
  }
  await answer(new RegExp('/plans/' + plan + '$'), (x) => { x.draft.via = null })
  await answer(/\/report$/, (x) => {
    for (const o of x.routes[0].options) Object.assign(o, { approvable: false, missing: ['pavimentação', 'avisos oficiais'], roadPercent: 99.99 })
  })
  await visit()
  await finished()
  assert.match(await el('[data-testid=unavailable]').innerText(), /pavimento de \d+ m do caminho. A Rota 2 está completa/)
  await fits('incompleta')
  await click('Ver a Rota 2')
  assert.equal(await page.getByRole('button', { name: 'Programar esta saída' }).isEnabled(), true)
  await answer(/\/report$/, (x) => { x.routes[0].options = null })
  await visit()
  await page.getByText('Não foi possível abrir esta página').waitFor()
  assert.equal(errors.length, 0)
  await fits('erro')
  assert.equal(await page.getByRole('link', { name: 'Voltar ao início' }).count(), 1)
  await click('Tentar de novo')
  await finished()

  await page.route(/\/options\/[^/]+$/, (r) => r.fulfill({ status: 401, json: {} }), { times: 1 })
  await el('.cell[aria-pressed=false]').first().click()
  await page.getByText(/sessão expirou/).waitFor()
  await login('ana', process.env.Demo__Driver)
  await page.getByRole('heading', { name: 'Página não encontrada' }).waitFor()
  assert.equal(await el('.analysis').count(), 0)
  await leave()
  await manager()

  await open('/planejar/' + plan)
  await heading('Editar viagem')
  await el('[name=loadKg]').fill('450')
  await click('Analisar viagem')
  await finished()
  assert.equal(sent.analyze, before.analyze + 1)

  await click('Programar esta saída')
  for (const box of await el('dialog form > .checks input').all()) await box.check()
  await page.screenshot({ path: out + 'full-programar.png' })
  await el('dialog .primary').click()
  await click('Enviar roteiro ao motorista')
  await click('Roteiro com', false).catch(() => {})
  await fits('programada')
  await open('/')
  await el('.board li').first().waitFor()
  await fits('painel')
  const alert = (x) => ({ ...x, status: 3, alertReason: 'WorseBand' })
  const pretend = [[/\/recent\?status=2/, (x) => x.map(alert)], [new RegExp('/plans/' + plan + '$'), alert]]
  for (const [url, change] of pretend)
    await page.route(url, async (r) => {
      const response = await r.fetch()
      await r.fulfill({ response, json: change(await response.json()) })
    })
  await open('/empresa')
  await open('/')
  await el('.alert-sign').waitFor()
  await fits('painel-alerta')
  await el('.alert-sign').click()
  await page.getByText('Esta viagem pede atenção.').waitFor()
  await fits('alerta')
  for (const [url] of pretend) await page.unroute(url)
  await open('/viagens')
  await el('.trips a').first().waitFor()
  await fits('viagens')
  for (const [hash, title] of [['veiculos', 'Veículos'], ['cargas', 'Cargas'], ['equipe', 'Equipe'], ['empresa', /./], ['avisos', 'Avisos']]) {
    await open('/' + hash)
    await heading(title)
    await page.waitForFunction(() => !document.querySelector('.loading'))
    await fits(hash)
  }
  await open('/veiculos')
  await el('.cards button').first().click()
  await page.screenshot({ path: out + 'full-veiculo.png' })
  await el('dialog [name=category]').fill('VUC urbano')
  await click('Salvar')
  await page.getByText('VUC urbano').waitFor()
  await open('/cargas')
  await el('.data button').first().click()
  await click('Salvar')
  await page.getByText('Carga salva').waitFor()

  await leave()
  await login('ana', process.env.Demo__Driver)
  await el('.trip-sign').waitFor()
  await fits('roteiros')
  await el('.trip-sign').click()
  await el('.itinerary').waitFor()
  await fits('roteiro')
  await click('Iniciar viagem')
  await click('Cheguei ao destino')
  await page.getByText('Concluída', { exact: true }).waitFor()
  await open('/viagens')
  await page.getByText(/Previsto .*feito/).waitFor()
  await fits('historico')
  await leave()
  await manager()
  await open('/relatorios')
  await el('.data tbody tr').waitFor()
  await fits('relatorios')
  const file = page.waitForEvent('download')
  await click('CSV')
  assert.match((await file).suggestedFilename(), /\.csv$/)
}

async function connections() {
  await open('/empresa')
  await el('[name=phone]').fill('(61) 3333-0000')
  await click('Salvar contato')
  await page.getByText('Contato salvo').waitFor()
  await fits('empresa')
  await fill('Brasília', 'Goiânia')
  await click('Analisar viagem')
  await finished()
  await click('Programar esta saída')
  for (const box of await el('dialog form > .checks input').all()) await box.check()
  for (const box of await el('.offer-choice input[type=checkbox]').all()) await box.check()
  await el('[name=volume0]').fill('10')
  await fits('programar')
  await el('dialog .primary').click()
  await page.getByText('Espaço livre na viagem: ').waitFor()
  await page.getByText('Volta vazia: ').waitFor()
  await fits('viagem')
  await open('/conexoes/ofertas')
  await el('.posts li').nth(1).waitFor()
  await fits('ofertas')
  await click('Alterar espaço')
  await el('dialog [name=kg]').fill('900')
  await click('Salvar')
  await page.getByText('900 kg, 10 m³ livres').waitFor()
  await open('/conexoes')
  await heading('Conexões')
  await fits('vazia')
  await leave()

  await login('coop', process.env.Demo__Manager)
  await open('/conexoes/nova')
  await heading('Nova demanda')
  await pick('Coleta', 'Brasília')
  await pick('Entrega', 'Goiânia')
  const local = (days) => new Date(Date.now() + days * 86400000 - 3 * 3600000).toISOString().slice(0, 16)
  await el('[name=pickupFrom]').fill(local(0))
  await el('[name=pickupUntil]').fill(local(5))
  await el('[name=cargoId]').selectOption({ label: 'Peças embaladas' })
  await el('[name=kg]').fill('500')
  await el('[name=volume]').fill('4')
  await fits('demanda')
  await click('Publicar')
  await page.getByText('1 oportunidade', { exact: true }).waitFor()
  await fits('demandas')
  await page.getByRole('link', { name: 'Alterar' }).first().click()
  await heading('Alterar demanda')
  await open('/conexoes')
  await el('.matches a').first().waitFor()
  await fits('oportunidades')
  await el('.matches a').first().click()
  await click('Tenho interesse')
  await page.getByText(/Interesse enviado. Você recebe/).waitFor()
  assert.equal(await el('.contact').count(), 0)
  await fits('interesse')
  await leave()

  await manager()
  await el('.home-connections .matches a').waitFor()
  await fits('painel')
  await open('/avisos')
  await page.getByText('Uma empresa tem interesse.', { exact: false }).click()
  await click('Aceitar e trocar contatos')
  await page.getByText('coop@routecast.invalid').waitFor()
  await fits('aceita')
  await open('/relatorios')
  await page.getByText('Conexões fechadas no período').waitFor()
  await fits('relatorios')
  const file = page.waitForEvent('download')
  await click('CSV das conexões')
  assert.match((await file).suggestedFilename(), /^conexoes-.*\.csv$/)
  await open('/conexoes/nova')
  await click('Tenho espaço livre')
  await heading('Nova oferta')
  await fits('oferta')
  await leave()
  await login('coop', process.env.Demo__Manager)
  await open('/conexoes')
  await el('.matches a').first().click()
  await page.getByText('gestor@routecast.invalid').waitFor()
  await page.getByText('6133330000').waitFor()
}

async function driver() {
  const plan = async (options = {}) => {
    await fill('Brasília', 'Goiânia')
    if (options.driver) await el('[name=driverId]').selectOption({ label: options.driver })
    await click('Analisar viagem')
    await finished()
  }
  const schedule = async () => {
    await click('Programar esta saída')
    for (const box of await el('dialog form > .checks input').all()) await box.check()
    await el('dialog .primary').click()
    await page.getByRole('button', { name: 'Enviar roteiro ao motorista' }).waitFor()
  }
  await plan()
  await schedule()
  await click('Enviar roteiro ao motorista')
  await page.getByText('O motorista ainda não abriu').waitFor()
  await plan()
  await page.getByText('Ana • Teste já tem viagem nesse horário.').waitFor()
  assert.equal(await page.getByRole('button', { name: 'Programar esta saída' }).isEnabled(), false)
  await fits('conflito')
  await plan({ driver: 'Carlos • Teste' })
  await schedule()
  await open('/veiculos')
  await page.getByText('2 unidades').waitFor()
  await page.locator('.cards button', { hasText: 'TST1A01' }).click()
  await el('dialog [name=units]').fill('1')
  await click('Salvar')
  await page.getByText(/Mantenha pelo menos 2 unidades/).waitFor()
  await page.screenshot({ path: out + 'driver-unidades.png' })
  await click('Fechar')
  await open('/empresa')
  await el('[name=leadMinutes]').selectOption('45')
  await click('Salvar antecedência')
  await page.getByText('Antecedência salva').waitFor()

  await open('/assinatura')
  await heading('Plano e assinatura')
  await fits('planos')
  await click('Assinar o Escalável')
  await page.screenshot({ path: out + 'driver-assinar.png' })
  await click('Ir para o pagamento')
  await page.getByText('Pagamento confirmado', { exact: false }).waitFor()
  await page.getByText('R$ 179,90').nth(1).waitFor()
  await click('Voltar ao Gratuito')
  await click('Confirmar')
  await page.getByText(/volta ao Gratuito/).waitFor()
  await fits('assinatura')
  await click('Manter o Escalável')
  await page.getByText('Mudança agendada').waitFor({ state: 'detached' })
  await leave()

  if (engine !== 'webkit') await page.context().grantPermissions(['notifications'], { origin: base })
  await login('ana', process.env.Demo__Driver)
  await el('.trip-sign').waitFor()
  await fits('hoje')
  await open('/avisos')
  await page.getByText('Você recebeu um novo roteiro.').click()
  await el('.itinerary').waitFor()
  await fits('roteiro')
  await click('Ver no mapa')
  await el('.driver-map .leaflet-overlay-pane path').first().waitFor()
  await open('/perfil')
  await heading('Meu perfil')
  await fits('perfil')
  await el('[name=name]').fill('Ana Souza')
  await click('Salvar dados')
  await page.getByText('Dados salvos').waitFor()
  assert.deepEqual(await page.evaluate(async () => {
    const r = await navigator.serviceWorker.getRegistration('/app/')
    return [r.active.state, (await (await caches.open('routecast')).keys()).length > 1]
  }), ['activated', true])

  await page.goto(base + '/app/#/')
  await el('.trip-sign').waitFor()
  if (engine === 'chromium') {
    await page.context().setOffline(true)
    await page.reload()
    await page.getByText('Sem internet.', { exact: false }).waitFor()
  }
  await el('.trip-sign').click()
  await el('.itinerary').waitFor()
  await fits(engine === 'chromium' ? 'sem-internet' : 'viagem')
  await page.context().setOffline(false)
  await page.reload()
  await el('.itinerary').waitFor()
  await click('Iniciar viagem')
  await el('[data-testid=adjusted]').waitFor()
  await fits('andamento')
  await leave()
  assert.equal(await page.evaluate(() => Object.keys(localStorage).length), 0)
}

try {
  await page.goto(base + '/app')
  await manager()
  await el('.page-head').waitFor()
  await { full, gaps, budget, connections, driver }[scenario]()
  assert.deepEqual(errors, [])
  console.log('PASS', scenario, JSON.stringify({ sent, cells: report?.progress.total, ms: report?.diagnostics.milliseconds }))
} catch (e) {
  console.log('FAIL', scenario, String(e.stack).slice(0, 900), await el('[role=alert]').allInnerTexts().catch(() => []), errors)
  await page.screenshot({ path: out + 'falha-' + scenario + '.png', fullPage: true })
  process.exitCode = 1
} finally {
  await browser.close()
}
