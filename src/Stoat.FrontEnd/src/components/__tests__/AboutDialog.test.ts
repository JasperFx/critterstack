import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import AboutDialog from '../AboutDialog.vue'

const about = {
  version: '0.6.0',
  docs: 'https://critterstack.jasperfx.net',
  releaseNotes: 'https://github.com/JasperFx/critterstack/releases',
}

function stubFetch() {
  vi.stubGlobal('fetch', (url: string) =>
    Promise.resolve({ ok: url === '/api/about', status: 200, json: () => Promise.resolve(about) } as Response))
}

async function render() {
  const wrapper = mount(AboutDialog, { props: { open: true }, global: { stubs: { teleport: true } } })
  await flushPromises()
  return wrapper
}

describe('AboutDialog', () => {
  beforeEach(stubFetch)
  afterEach(() => vi.unstubAllGlobals())

  it('shows the version and where the docs and release notes are', async () => {
    const dialog = await render()

    expect(dialog.find('[data-testid="about-version"]').text()).toBe('0.6.0')
    expect(dialog.find('[data-testid="about-docs"]').attributes('href')).toBe('https://critterstack.jasperfx.net')
    expect(dialog.find('[data-testid="about-release-notes"]').attributes('href')).toBe('https://github.com/JasperFx/critterstack/releases')
  })

  it('says so when the server predates the About dialog', async () => {
    vi.stubGlobal('fetch', () => Promise.resolve({ ok: false, status: 404, json: () => Promise.resolve({}) } as Response))
    const dialog = await render()
    expect(dialog.find('[data-testid="about-unavailable"]').exists()).toBe(true)
  })
})
