import { onMounted, onUnmounted, ref, type Ref } from 'vue'

/**
 * Whether an element has scrolled off the top of the window. Off the bottom is not past it, so an element still to come reads false.
 */
export function useScrolledPast(target: Ref<HTMLElement | null>): Ref<boolean> {
  const past = ref(false)
  let observer: IntersectionObserver | null = null

  onMounted(() => {
    if (!target.value || typeof IntersectionObserver === 'undefined') return
    observer = new IntersectionObserver(([entry]) => {
      past.value = !!entry && !entry.isIntersecting && entry.boundingClientRect.bottom <= 0
    })
    observer.observe(target.value)
  })

  onUnmounted(() => observer?.disconnect())

  return past
}
