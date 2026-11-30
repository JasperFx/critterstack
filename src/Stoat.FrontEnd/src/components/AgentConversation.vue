<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import { ElMessage } from 'element-plus'
import ResumeCommand from '@/components/ResumeCommand.vue'
import { currentActor } from '@/lib/actor'
import { dismissQuestion, fetchConversation, replyEffect, sendReply, when, type NodeConversation } from '@/lib/conversation'

/**
 * The conversation with the agent on one node (stoat#141), the body the chat dialog and the queue (stoat#223) both show: the question it is waiting on with its options and its default, its
 * recent context (its last report, its output), every question and answer on the node so far, and a reply box. Where the
 * reply goes is the server's to decide: the agent parked in ask_person gets it at once; an exited agent's session is
 * resumed with it by the plan runner, and its output shows here as it works.
 */
const props = defineProps<{ plan: string; node: string; active: boolean }>()
const emit = defineEmits<{ sent: [] }>()

const conversation = ref<NodeConversation | null>(null)
const reply = ref('')
const sending = ref(false)

/** While open the chat is followed, since an agent working with an answer reports nothing as a push. */
const POLL_MS = 5_000
let timer: ReturnType<typeof setInterval> | null = null

async function load(): Promise<void> {
  const next = await fetchConversation(props.plan, props.node)
  if (next) conversation.value = next
}

function stop(): void {
  if (timer !== null) clearInterval(timer)
  timer = null
}

watch(
  () => [props.active, props.plan, props.node] as const,
  ([active]) => {
    stop()
    if (!active) return
    conversation.value = null
    reply.value = ''
    void load().then(() => {
      // An answer the agent offered as its default is the likeliest reply: start from it, never send it unasked.
      const waiting = conversation.value?.waiting
      if (waiting && !reply.value) reply.value = waiting.recommended ?? ''
    })
    timer = setInterval(() => void load(), POLL_MS)
  },
  { immediate: true },
)
onUnmounted(stop)

const waiting = computed(() => conversation.value?.waiting ?? null)
const effect = computed(() => replyEffect(waiting.value))
const pending = computed(() => (conversation.value?.answers ?? []).filter((x) => x.state === 'queued' || x.state === 'sent'))
const refused = computed(() => (conversation.value?.answers ?? []).find((x) => x.state === 'refused') ?? null)

async function send(): Promise<void> {
  const text = reply.value.trim()
  if (!text || sending.value) return
  sending.value = true
  try {
    const sent = await sendReply(props.plan, props.node, text, currentActor())
    if (!sent.ok) {
      ElMessage.error(`Not sent: ${sent.reason}`)
      return
    }
    reply.value = ''
    ElMessage.success(
      sent.sent === 'claim' ? 'Sent: the agent carries on with it'
        : sent.sent === 'plan' ? 'Sent: kept on the plan for the runner to resume the agent with'
          : 'Sent: the runner resumes the agent with it',
    )
    emit('sent')
    await load()
  } finally {
    sending.value = false
  }
}

/** Kept on the plan (stoat#230): only then can a person let it go here; the node may run again. */
const dismissable = computed(() => waiting.value?.source === 'runner' && !!waiting.value.questionId)

async function dismiss(): Promise<void> {
  const question = waiting.value?.questionId
  if (!question || sending.value) return
  sending.value = true
  try {
    const done = await dismissQuestion(props.plan, props.node, question, currentActor())
    if (!done.ok) {
      ElMessage.error(`Not dismissed: ${done.reason}`)
      return
    }
    ElMessage.success('Dismissed: the node may run again')
    emit('sent')
    await load()
  } finally {
    sending.value = false
  }
}
</script>

<template>
  <div class="bm-agent-conversation">
    <div v-if="!conversation" class="bm-chat-loading">Loading the conversation…</div>
    <template v-else>
      <div class="bm-chat-title">{{ conversation.title }}</div>

      <section class="bm-chat-context" aria-label="The agent's context">
        <div v-if="conversation.context.claimedBy" class="bm-chat-holder">
          ⚑ {{ conversation.context.claimedBy }}
          <router-link v-if="conversation.context.session" :to="{ name: 'agent', params: { sessionId: conversation.context.session } }">agent page</router-link>
          <a v-if="conversation.context.link" :href="conversation.context.link" target="_blank" rel="noopener">its session ↗</a>
        </div>
        <div v-if="conversation.context.note" class="bm-chat-note" data-testid="chat-note">
          <span class="bm-chat-label">last report</span> {{ conversation.context.note }}
        </div>
        <div v-if="conversation.context.agentWorking" class="bm-chat-working" data-testid="chat-working">
          ⟳ the agent is working with the answer
        </div>
        <pre v-if="conversation.context.tail" class="bm-chat-tail" data-testid="chat-tail">{{ conversation.context.tail }}</pre>
        <ResumeCommand
          v-if="conversation.context.resume"
          :resume="{ session: '', worktree: '', command: conversation.context.resume }"
          compact
        />
      </section>

      <ol class="bm-chat-entries" aria-label="The conversation">
        <li v-for="(entry, index) in conversation.entries" :key="index" class="bm-chat-entry" :data-role="entry.role" :data-kind="entry.kind">
          <div class="bm-chat-who">{{ entry.who }}<span class="bm-chat-when">{{ when(entry.at) }}</span></div>
          <div class="bm-chat-text">{{ entry.text }}</div>
        </li>
        <li v-if="conversation.entries.length === 0 && !waiting" class="bm-chat-empty">No questions on this node yet.</li>
      </ol>

      <section v-if="waiting" class="bm-chat-waiting" data-testid="chat-waiting">
        <div class="bm-chat-who">
          <template v-if="waiting.callout === 'fix'">the runner stopped fixing its pull request</template>
          <template v-else>
            {{ waiting.agent ?? 'its agent' }}
            {{ waiting.source === 'runner' ? (waiting.asked ? 'asked, then exited' : 'stopped with these words') : 'is waiting on' }}
          </template>
          <span class="bm-chat-when">{{ when(waiting.askedAt) }}</span>
        </div>
        <div class="bm-chat-text">{{ waiting.text }}</div>
        <div v-if="waiting.options.length" class="bm-chat-options">
          <button
            v-for="option in waiting.options"
            :key="option"
            type="button"
            class="bm-chat-option"
            :class="{ 'is-recommended': option === waiting.recommended }"
            @click="reply = option"
          >{{ option }}</button>
        </div>
        <div v-if="waiting.recommended" class="bm-chat-default">If nobody answers, it goes with: {{ waiting.recommended }}</div>
        <div v-if="waiting.timedOutAt" class="bm-chat-timed-out" data-testid="chat-timed-out">
          ⏱ it stopped waiting {{ when(waiting.timedOutAt) }}
        </div>
      </section>

      <div v-if="pending.length" class="bm-chat-pending">Your answer is with the runner, which is resuming the agent…</div>
      <div v-else-if="refused && !waiting" class="bm-chat-refused">The runner could not resume the agent: {{ refused.reason }}</div>

      <form class="bm-chat-reply" @submit.prevent="send">
        <textarea
          v-model="reply"
          class="bm-chat-input"
          rows="3"
          :disabled="!waiting"
          :placeholder="waiting ? 'Your answer' : 'Nothing is waiting on an answer'"
          data-testid="chat-input"
        />
        <div class="bm-chat-actions">
          <span class="bm-chat-effect">{{ effect }}</span>
          <button
            v-if="dismissable"
            type="button"
            class="bm-chat-dismiss"
            :disabled="sending"
            title="Let the question go unanswered: the node may run again"
            data-testid="chat-dismiss"
            @click="dismiss"
          >Dismiss</button>
          <button type="submit" class="bm-chat-send" :disabled="!waiting || !reply.trim() || sending" data-testid="chat-send">Send</button>
        </div>
      </form>
    </template>
  </div>
</template>

<style scoped>
.bm-chat-title {
  font-weight: 600;
  margin-bottom: 8px;
}

.bm-chat-context {
  display: flex;
  flex-direction: column;
  gap: 4px;
  font-size: 12px;
  color: var(--stoat-neutral-500);
  margin-bottom: 10px;
}

.bm-chat-holder a {
  margin-left: 8px;
}

.bm-chat-label {
  text-transform: uppercase;
  font-size: 10px;
  letter-spacing: 0.04em;
  margin-right: 4px;
}

.bm-chat-tail {
  max-height: 140px;
  overflow: auto;
  margin: 0;
  padding: 6px 8px;
  font-size: 11px;
  background: var(--el-fill-color-light);
  border-radius: 4px;
  white-space: pre-wrap;
}

.bm-chat-entries {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 8px;
  max-height: 320px;
  overflow: auto;
}

.bm-chat-entry,
.bm-chat-waiting {
  padding: 6px 10px;
  border-radius: 6px;
  background: var(--el-fill-color-lighter);
  max-width: 85%;
}

.bm-chat-entry[data-role='person'],
.bm-chat-entry[data-role='lead'] {
  align-self: flex-end;
  background: var(--el-color-primary-light-9);
}

.bm-chat-waiting {
  margin-top: 10px;
  border: 1px solid var(--el-color-warning-light-5);
  max-width: none;
}

.bm-chat-who {
  font-size: 11px;
  color: var(--stoat-neutral-500);
}

.bm-chat-when {
  margin-left: 6px;
}

.bm-chat-text {
  white-space: pre-wrap;
  font-size: 13px;
}

.bm-chat-options {
  display: flex;
  flex-wrap: wrap;
  gap: 6px;
  margin-top: 6px;
}

.bm-chat-option {
  border: 1px solid var(--bm-divider);
  background: none;
  border-radius: 12px;
  padding: 2px 10px;
  cursor: pointer;
  font-size: 12px;
}

.bm-chat-option.is-recommended {
  border-color: var(--el-color-primary);
}

.bm-chat-default,
.bm-chat-timed-out,
.bm-chat-pending,
.bm-chat-refused,
.bm-chat-working {
  font-size: 12px;
  margin-top: 4px;
}

.bm-chat-timed-out,
.bm-chat-refused {
  color: var(--bm-state-failed);
}

.bm-chat-reply {
  margin-top: 12px;
}

.bm-chat-input {
  width: 100%;
  box-sizing: border-box;
  font: inherit;
  padding: 6px 8px;
}

.bm-chat-actions {
  display: flex;
  align-items: center;
  gap: 12px;
  margin-top: 6px;
}

.bm-chat-effect {
  flex: 1;
  font-size: 12px;
  color: var(--stoat-neutral-500);
}
</style>
