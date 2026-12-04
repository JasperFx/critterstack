import { useEventModelStore } from '@/stores/event-model-store'
import { useMemoriesStore, type MemoryChange } from '@/stores/memories-store'
import { usePlansStore, type NodeRunActivity, type PlanStatus } from '@/stores/plans-store'
import { useRunsStore } from '@/stores/runs-store'
import type {
  BatchedWebSocketPayload,
  LaneFinished,
  LaneStarted,
  MonitorEnvelope,
  ResourceRecycled,
  RetryScheduled,
  RunFinished,
  RunHeartbeat,
  RunProgress,
  RunStarted,
  ScenarioFinished,
  ScenarioStarted,
  StepFinished,
  StepProgress,
  StepStarted,
  TestFinished,
  TestStalled,
  TestStarted,
  TrackHealed,
  WorkerFaulted,
  WorkerStarted,
} from './monitor-events'

/**
 * Fan incoming SignalR envelopes out to the Pinia stores — the CritterWatch dispatcher
 * pattern: one switch on the snake_case message type name, stores never touch SignalR
 * themselves.
 *
 * ONE switch for both halves of the merged SPA, which works because the two vocabularies are
 * disjoint: run events are MonitorEvents and the coordination event is plan_status_updated.
 *
 * ⚠️ The outer envelope type is NOT disjoint. Both hosts' accumulators emit a record named
 * BatchedWebSocketPayload, so both arrive as `batched_web_socket_payload` and nothing on the
 * wire says which side sent it. That is harmless HERE and only here: the two records are
 * structurally identical ({ items: [{ type, data }] }), so one unwrap serves both and the inner
 * items carry the discriminator that matters. Do not add a case that treats the outer frame as
 * belonging to one half.
 */
export function relayToStore(message: unknown): void {
  const envelope = (typeof message === 'string' ? JSON.parse(message) : message) as MonitorEnvelope
  if (!envelope || typeof envelope.type !== 'string') return

  const runs = useRunsStore()

  switch (envelope.type) {
    case 'batched_web_socket_payload': {
      // Server-side batched frame: unwrap and dispatch each inner {type, data} item in
      // order — every item is exactly the per-event envelope the cases below handle.
      const batch = envelope.data as BatchedWebSocketPayload
      for (const item of batch?.items ?? []) {
        relayToStore(item)
      }
      break
    }
    case 'run_started':
      runs.handleRunStarted(envelope.data as RunStarted)
      break
    case 'run_heartbeat':
      runs.handleRunHeartbeat(envelope.data as RunHeartbeat)
      break
    case 'run_finished':
      runs.handleRunFinished(envelope.data as RunFinished)
      break
    case 'scenario_started':
      runs.handleScenarioStarted(envelope.data as ScenarioStarted)
      break
    case 'scenario_finished':
      runs.handleScenarioFinished(envelope.data as ScenarioFinished)
      break
    case 'retry_scheduled':
      runs.handleRetryScheduled(envelope.data as RetryScheduled)
      break
    case 'step_started':
      runs.handleStepStarted(envelope.data as StepStarted)
      break
    case 'step_finished':
      runs.handleStepFinished(envelope.data as StepFinished)
      break
    case 'step_progress':
      runs.handleStepProgress(envelope.data as StepProgress)
      break
    case 'lane_started':
      runs.handleLaneStarted(envelope.data as LaneStarted)
      break
    case 'lane_finished':
      runs.handleLaneFinished(envelope.data as LaneFinished)
      break
    case 'resource_recycled':
      runs.handleResourceRecycled(envelope.data as ResourceRecycled)
      break
    case 'worker_faulted':
      runs.handleWorkerFaulted(envelope.data as WorkerFaulted)
      break
    case 'worker_started':
      runs.handleWorkerStarted(envelope.data as WorkerStarted)
      break
    case 'test_stalled':
      runs.handleTestStalled(envelope.data as TestStalled)
      break
    case 'run_progress':
      runs.handleRunProgress(envelope.data as RunProgress)
      break
    case 'test_started':
      runs.handleTestStarted(envelope.data as TestStarted)
      break
    case 'test_finished':
      runs.handleTestFinished(envelope.data as TestFinished)
      break
    case 'track_healed':
      runs.handleTrackHealed(envelope.data as TrackHealed)
      break
    // *CASE ABOVE* -- generated cases are inserted above this line; keep it.
    // Issue #169 — hand-written, and deliberately BELOW the marker: EventModelChanged is not a
    // MonitorEvent, so the generator that fills the block above will never emit it and would
    // otherwise be entitled to clobber anything it found in there.
    //
    // The push carries the model's NAME, not the document — a whole-document replace can be large,
    // and the page already has a GET that serves it. Re-fetching keeps one definition of how a
    // model is loaded instead of two that can disagree.
    case 'event_model_changed': {
      const model = useEventModelStore()
      void model.refresh()
      void model.loadHalves()
      void model.loadChoices()
      break
    }
    // A tool's warnings were pushed, or one was dismissed or restored. Same shape as the model: a name, and
    // the page re-reads its GET.
    case 'model_warnings_changed':
      void useEventModelStore().loadWarnings()
      break
    // Coordination's one pushed message. The server re-derives a plan's status whenever the
    // coordination store changes and pushes the same shape GET /api/plans/{slug}/status returns,
    // so the fold is a replace, not a reduction.
    case 'plan_status_updated': {
      const update = envelope.data as { slug: string; status: PlanStatus }
      if (update?.slug && update.status) usePlansStore().applyStatus(update.slug, update.status)
      break
    }
    // A memory was recorded, revised, refiled, linked, archived or restored — by an
    // agent over MCP as often as by this screen. Hand-written below the marker for the same reason
    // as event_model_changed: it is not a MonitorEvent.
    case 'memory_changed':
      useMemoriesStore().notify(envelope.data as MemoryChange)
      break
    // A run tagged for a plan node started, moved or finished (critterstack#16). Not a MonitorEvent either: the run's own events
    // reach the runs store above; this one says which node it speaks for.
    case 'node_run_activity': {
      const activity = envelope.data as NodeRunActivity
      if (activity?.plan && activity.node) usePlansStore().noteRunActivity(activity)
      break
    }
    default:
      // Unknown message types are forward-compatibility, not errors.
      break
  }
}
