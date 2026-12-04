import { describe, expect, it } from 'vitest'
import { consoleAlert, loadConsoleAlert } from '@/lib/consoleAlert'
import { alertCount, alertItems } from '@/lib/personAlerts'
import { buildNeedsHuman, type RosterSession } from '@/lib/needsHuman'
import type { PlanStatus } from '@/stores/plans-store'

/**
 * The run console's bar (critterstack#56) counts what waits on a person from the same reads and the same functions as the SPA's
 * ⚑, so the two bars cannot disagree.
 */
const waiting: RosterSession = {
  sessionId: 'sess-asking', name: 'asking', state: 'awaiting-input', waitingFor: 'permission prompt', cwd: '/code/critterstack', repository: 'JasperFx/critterstack',
} as unknown as RosterSession

function respond(value: unknown, ok = true) {
  return Promise.resolve({ ok, status: ok ? 200 : 500, json: () => Promise.resolve(value) } as Response)
}

describe('consoleAlert', () => {
  it('is the SPA’s own count and tone', () => {
    const alert = consoleAlert({}, [waiting])
    expect(alert.count).toBe(alertCount(alertItems(buildNeedsHuman({}, [waiting]))))
    expect(alert.count).toBeGreaterThan(0)
    expect(alert.tone).toBe('urgent')
    expect(consoleAlert({}, [])).toEqual({ count: 0, tone: 'clear', title: 'Nothing is waiting on you' })
  })
})

describe('loadConsoleAlert', () => {
  it('reads the plans, each valid plan’s status and the roster, as the SPA does', async () => {
    const asked: string[] = []
    const fetchImpl = ((url: string) => {
      asked.push(url)
      if (url === '/api/plans') return respond([{ slug: 'train', valid: true }, { slug: 'broken', valid: false }])
      if (url === '/api/agents') return respond({ sessions: [waiting] })
      if (url === '/api/plans/train/status') return respond({ slug: 'train', nodes: [] } as unknown as PlanStatus)
      return respond({}, false)
    }) as unknown as typeof fetch

    const alert = await loadConsoleAlert(fetchImpl)

    expect(asked.sort()).toEqual(['/api/agents', '/api/plans', '/api/plans/train/status'])
    expect(alert?.tone).toBe('urgent')
  })

  it('says nothing when the server cannot answer, so the bar keeps what it drew', async () => {
    expect(await loadConsoleAlert((() => Promise.reject(new Error('offline'))) as unknown as typeof fetch)).toBeNull()
    expect(await loadConsoleAlert((() => respond({}, false)) as unknown as typeof fetch)).toBeNull()
  })
})
