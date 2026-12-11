// Captures the docs' screenshots from a seeded critterstack server (build/screenshots/README.md).
//
//   node capture.mjs <server url> <output folder> [name ...]
//
// One browser, light theme, a 1280x800 window at twice the pixels, UTC and en-US so the times read the same wherever it
// runs. Each shot names the page it is for in docs/guide; the names are the files the pages reference.
import { chromium } from 'playwright'
import path from 'node:path'

const [base, out, ...only] = process.argv.slice(2)
if (!base || !out) {
  console.error('usage: node capture.mjs <server url> <output folder> [name ...]')
  process.exit(2)
}

const viewport = { width: 1280, height: 800 }
const browser = await chromium.launch()

const settle = async (page) => {
  await page.waitForLoadState('networkidle')
  // Nothing hovered: a tooltip left over from a click must not end up in the picture.
  await page.mouse.move(viewport.width - 4, viewport.height - 4)
  await page.waitForTimeout(800)
}

const open = async (page, route) => {
  await page.goto(base + route, { waitUntil: 'networkidle' })
  // The top bar's ⚑ count appears once every plan's status is in.
  await page.getByTestId('alert-count').waitFor({ timeout: 30_000 }).catch(() => {})
  await settle(page)
}

const shots = [
  // guide/index.md, guide/first-agent.md, guide/installation.md
  ['ready-board', async (page) => { await open(page, '/') }],

  // guide/people.md: the same board in the dark theme
  ['ready-board-dark', async (page) => { await open(page, '/') }, { colorScheme: 'dark' }],

  // guide/installation.md, guide/plans.md (the Plans page)
  ['plans', async (page) => { await open(page, '/plans') }],

  // guide/plans.md: the graph, its bands, the ✋ You lens and the needs panel
  ['plan-graph', async (page) => {
    await open(page, '/plans/saga-insight?done=on')
    await page.getByRole('button', { name: /You \d/ }).first().click()
    await settle(page)
  }, { height: 1000 }],

  // guide/gates.md: a gate zoomed in, with its steps
  ['node-gate', async (page) => { await open(page, '/plans/saga-insight/nodes/saga-gate') }, { height: 1000 }],

  // guide/people.md: the ⚑ menu, then the queue on a question, which is the chat
  ['waiting-menu', async (page) => {
    await open(page, '/')
    await page.getByTestId('alert-badge').click()
    await settle(page)
  }],
  ['person-queue', async (page) => {
    await open(page, '/')
    await page.getByTestId('alert-badge').click()
    await settle(page)
    await page.getByTestId('alert-work-through').click()
    await settle(page)
  }],

  // guide/installation.md, guide/people.md
  ['agents', async (page) => { await open(page, '/agents') }, { height: 1000 }],
  ['timeline', async (page) => { await open(page, '/timeline') }],

  // guide/plans.md (repository sections), guide/people.md, guide/installation.md
  ['repositories', async (page) => { await open(page, '/repositories') }],

  // guide/installation.md, guide/run-board.md: the run board with the red suite opened
  ['runs', async (page) => {
    await open(page, '/runs')
    await page.getByLabel('Expand PostgresqlTests').click()
    await settle(page)
  }],

  // guide/installation.md, guide/people.md
  ['memories', async (page) => {
    await open(page, '/memories')
    await page.getByText('The durability agent owns the scheduled-job poll').first().click()
    await settle(page)
  }],

  // guide/event-model.md: the canvas, then its halves and its warnings
  ['event-model', async (page) => { await open(page, '/event-model?model=CritterCrush') }],
  ['event-model-halves', async (page) => {
    await open(page, '/event-model?model=CritterCrush')
    await page.getByTestId('open-halves').click()
    await settle(page)
  }],
  ['event-model-warnings', async (page) => {
    await open(page, '/event-model?model=CritterCrush')
    await page.getByTestId('open-warnings').click()
    await settle(page)
  }]
]

let failed = 0
for (const [name, take, options = {}] of shots) {
  if (only.length > 0 && !only.includes(name)) continue
  const context = await browser.newContext({
    viewport: { width: viewport.width, height: options.height ?? viewport.height },
    deviceScaleFactor: 2,
    colorScheme: options.colorScheme ?? 'light',
    timezoneId: 'UTC',
    locale: 'en-US'
  })
  const page = await context.newPage()
  try {
    await take(page)
    const file = path.join(out, `${name}.png`)
    await page.screenshot({ path: file })
    console.log(`  ${file}`)
  } catch (error) {
    failed++
    console.error(`  ${name} failed: ${error.message.split('\n')[0]}`)
  } finally {
    await context.close()
  }
}
await browser.close()
process.exit(failed > 0 ? 1 : 0)
