import { describe, expect, it } from 'vitest'
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join } from 'node:path'
import { applyTheme, contrastRatio, isDark, nextTheme, readTheme, saveTheme, THEME_KEY, THEME_PREPAINT, themeTitle } from '../theme'

/** Light, Dark or System (critterstack#73): the choice, its persistence, the script that applies it before first paint, and the palette. */

// vitest runs from the front end's folder, as the gate and `npx vitest run` both do.
const frontEnd = `${process.cwd()}/`
const read = (path: string) => readFileSync(join(frontEnd, path), 'utf8')

function memory(initial: Record<string, string> = {}) {
  const values = new Map(Object.entries(initial))
  return { getItem: (key: string) => values.get(key) ?? null, setItem: (key: string, value: string) => void values.set(key, value), values }
}

function root() {
  const classes = new Set<string>()
  const attributes = new Map<string, string>()
  return {
    classes,
    attributes,
    classList: { add: (x: string) => void classes.add(x), remove: (x: string) => void classes.delete(x) },
    setAttribute: (name: string, value: string) => void attributes.set(name, value),
  }
}

describe('the theme choice', () => {
  it('is System until a person picks, and a stored choice comes back', () => {
    expect(readTheme(memory())).toBe('system')
    expect(readTheme(memory({ [THEME_KEY]: 'nonsense' }))).toBe('system')

    const store = memory()
    saveTheme('dark', store)
    expect(store.values.get('critterstack.theme')).toBe('dark')
    expect(readTheme(store)).toBe('dark')
  })

  it('draws dark for Dark, and for System when the computer prefers dark', () => {
    expect(isDark('dark', false)).toBe(true)
    expect(isDark('light', true)).toBe(false)
    expect(isDark('system', true)).toBe(true)
    expect(isDark('system', false)).toBe(false)
  })

  it('puts the dark class and the choice on <html>, and takes the class back off', () => {
    const html = root()
    applyTheme(html, 'system', true)
    expect(html.classes.has('dark')).toBe(true)
    expect(html.attributes.get('data-theme')).toBe('system')
    applyTheme(html, 'light', true)
    expect(html.classes.has('dark')).toBe(false)
  })

  it('steps Light, Dark, System and round again, and says where System stands', () => {
    expect([nextTheme('light'), nextTheme('dark'), nextTheme('system')]).toEqual(['dark', 'system', 'light'])
    expect(themeTitle('system', true)).toBe('Theme: System (following this computer: dark). Click for Light.')
  })
})

describe('before first paint', () => {
  /** THEME_PREPAINT run against a stored choice and a system preference, with plain objects for the browser's. */
  function prepaint(stored: string | null, prefersDark = false) {
    const html = root()
    const run = new Function('localStorage', 'window', 'document', THEME_PREPAINT)
    run({ getItem: () => stored }, { matchMedia: () => ({ matches: prefersDark }) }, { documentElement: html })
    return html
  }

  it('index.html applies the stored choice in <head>, before any stylesheet and before the app loads', () => {
    const html = read('index.html')
    const script = html.indexOf(`<script data-cs-theme>${THEME_PREPAINT}</script>`)
    expect(script).toBeGreaterThan(html.indexOf('<head>'))
    expect(script).toBeLessThan(html.indexOf('<link\n      rel="stylesheet"'))
    expect(script).toBeLessThan(html.indexOf('/src/main.ts'))
  })

  it('the script reads the stored choice and sets the class', () => {
    expect(prepaint('dark').classes.has('dark')).toBe(true)
    expect(prepaint('dark').attributes.get('data-theme')).toBe('dark')
    expect(prepaint('light', true).classes.has('dark')).toBe(false)
    expect(prepaint(null, true).classes.has('dark')).toBe(true)
    expect(prepaint(null, true).attributes.get('data-theme')).toBe('system')
  })

  it('the host gives the run console the same script', () => {
    const shell = read('../CritterStack/Hosting/ConsoleShell.cs')
    const constant = /public const string ThemeScript =\s*([\s\S]*?);\n/.exec(shell)![1]!
    const joined = [...constant.matchAll(/"((?:[^"\\]|\\.)*)"/g)].map((x) => x[1]).join('')
    expect(joined).toBe(THEME_PREPAINT)
  })
})

// ------------------------------------------------------------------- the palette

/** Every `--name: value;` in the first block that opens with `selector {`. */
function tokens(css: string, selector: string): Map<string, string> {
  const start = css.indexOf(`${selector} {`)
  expect(start, `${selector} block`).toBeGreaterThanOrEqual(0)
  const body = css.slice(start, css.indexOf('\n}', start))
  return new Map([...body.matchAll(/(--[\w-]+):\s*([^;]+);/g)].map((x) => [x[1]!, x[2]!.trim()]))
}

function resolve(map: Map<string, string>, value: string): string {
  const reference = /^var\((--[\w-]+)\)$/.exec(value)
  return reference ? resolve(map, map.get(reference[1]!)!) : value
}

describe('the dark palette', () => {
  const css = read('src/styles/variables.css')
  const light = tokens(css, ':root')
  const dark = tokens(css, 'html.dark')
  // The dark block over the light one: a token defined as another token (--bm-link: var(--cs-accent-300)) follows it into dark.
  const merged = new Map([...light, ...dark])
  const value = (name: string) => resolve(merged, merged.get(name)!)

  it('gives every --cs-* and state token a dark value, so nothing is left light on the dark ground', () => {
    const named = [...light.keys()].filter((x) => (x.startsWith('--cs-') || x.startsWith('--bm-')) && !light.get(x)!.startsWith('var('))
    expect(named.filter((x) => !dark.has(x))).toEqual([])
  })

  it('keeps every ramp running from most contrast with the ground to least', () => {
    const ground = value('--cs-ground')
    for (const ramp of ['--cs-neutral', '--cs-accent']) {
      const ratios = [100, 200, 300, 400, 500, 600, 700, 800, 900].map((step) => contrastRatio(value(`${ramp}-${step}`), ground))
      expect(ratios, ramp).toEqual([...ratios].sort((a, b) => b - a))
    }
  })

  it('passes WCAG AA for text: the coat, links, the accent and every state, on the ground and on its own tint', () => {
    const ground = value('--cs-ground')
    expect(contrastRatio(value('--cs-coat'), ground)).toBeGreaterThanOrEqual(7)
    expect(contrastRatio(value('--bm-link'), ground)).toBeGreaterThanOrEqual(4.5)
    expect(contrastRatio(value('--cs-accent'), ground)).toBeGreaterThanOrEqual(4.5)
    expect(contrastRatio(value('--cs-accent'), value('--cs-surface'))).toBeGreaterThanOrEqual(4.5)
    expect(contrastRatio(value('--cs-neutral-500'), ground)).toBeGreaterThanOrEqual(4.5)

    for (const state of ['running', 'passed', 'failed', 'retrying', 'errored']) {
      expect(contrastRatio(value(`--bm-state-${state}`), ground), state).toBeGreaterThanOrEqual(4.5)
      expect(contrastRatio(value(`--bm-state-${state}`), value(`--bm-state-${state}-bg`)), `${state} on its tint`).toBeGreaterThanOrEqual(4.5)
    }
  })

  it('keeps the states told apart from one another', () => {
    const states = ['running', 'passed', 'failed', 'retrying', 'errored'].map((x) => value(`--bm-state-${x}`))
    expect(new Set(states).size).toBe(states.length)
  })

  it('maps the run console onto the same dark ground and states', () => {
    const shell = read('public/console-shell.css')
    const console = tokens(shell, 'html.dark')
    expect(console.get('--bc-ground')).toBe(value('--cs-ground'))
    expect(console.get('--bc-accent')).toBe(value('--cs-accent'))
    for (const state of ['running', 'passed', 'failed', 'retrying', 'errored'])
      expect(console.get(`--bm-state-${state}`), state).toBe(value(`--bm-state-${state}`))
    const bobcat = [...tokens(shell, ':root').keys()].filter((x) => x.startsWith('--bc-'))
    expect(bobcat.filter((x) => !console.has(x))).toEqual([])
  })
})

// ------------------------------------------------------------------- no colour outside variables.css

function files(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name)
    if (statSync(path).isDirectory()) return name === '__tests__' ? [] : files(path)
    return /\.(vue|ts|css)$/.test(name) ? [path] : []
  })
}

/** Comments out: a colour named in a comment, or an issue number such as #790, paints nothing. */
function code(text: string): string {
  return text.replace(/\/\*[\s\S]*?\*\//g, '').replace(/<!--[\s\S]*?-->/g, '').replace(/(^|[^:'"`])\/\/.*$/gm, '$1')
}

describe('custom properties', () => {
  // Read with a fallback and never defined, on purpose: the font stacks and the lane grid's column count, set inline.
  const readWithAFallback = ['--bm-font-mono', '--bm-mono', '--cs-font-mono', '--bm-lane-cols']

  it('are only read where the front end defines them, so a renamed token cannot leave a colour undefined', () => {
    const sources = files(join(frontEnd, 'src')).map((path) => ({ path, text: code(readFileSync(path, 'utf8')) }))
    const defined = new Set(sources.flatMap(({ text }) => [...text.matchAll(/(?:^|[\s{;'"])(--[a-zA-Z0-9-]+)['"]?\s*:/g)].map((m) => m[1])))
    const undefinedReads = sources.flatMap(({ path, text }) => [...text.matchAll(/var\((--[a-zA-Z0-9-]+)/g)]
      .map((m) => m[1]!)
      .filter((name) => !name.startsWith('--el-') && !defined.has(name) && !readWithAFallback.includes(name))
      .map((name) => `${path.slice(frontEnd.length)}: ${name}`))
    expect(undefinedReads).toEqual([])
  })
})

describe('colours', () => {
  it('are never hard-coded outside variables.css, so a new component cannot break dark mode quietly', () => {
    const literal = /#[0-9a-fA-F]{3,8}\b(?![\w-])|\brgba?\(|\bhsla?\(/
    const found = files(join(frontEnd, 'src'))
      .filter((path) => !path.endsWith('styles/variables.css') && !path.endsWith('messages/monitor-events.ts'))
      .flatMap((path) => code(readFileSync(path, 'utf8')).split('\n')
        .filter((line) => literal.test(line) && /(color|background|border|shadow|fill|stroke|outline|:\s*['"]#|['"]#[0-9a-fA-F])/i.test(line))
        .map((line) => `${path.slice(frontEnd.length)}: ${line.trim()}`))
    expect(found).toEqual([])
  })
})
