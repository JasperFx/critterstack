<script setup lang="ts">
import { computed } from 'vue'
import AgentConversation from '@/components/AgentConversation.vue'

/**
 * A chat with the agent on one node (stoat#141), in a dialog of its own: its question with the options and the default, its recent
 * context, every question and answer so far, and a reply box. The conversation itself is AgentConversation, which the queue shows too.
 */
const props = defineProps<{ plan: string; node: string; open: boolean }>()
const emit = defineEmits<{ close: [] }>()

const visible = computed({ get: () => props.open, set: (value: boolean) => { if (!value) emit('close') } })
</script>

<template>
  <el-dialog v-model="visible" :title="`${plan} / ${node}`" width="720px" class="bm-agent-chat">
    <AgentConversation :plan="plan" :node="node" :active="open" />
  </el-dialog>
</template>
