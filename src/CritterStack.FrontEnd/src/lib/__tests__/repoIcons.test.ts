import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { nextTick } from 'vue'
import RepoIcon from '@/components/RepoIcon.vue'
import { loadRepoIcons, repoIconUrl, repoIcons } from '@/lib/repoIcons'

describe('repository icons', () => {
  const manifest = { 'JasperFx/marten': '/api/repositories/JasperFx/marten/icon?v=364d4ca332d8' }

  it('finds a repository\'s icon whatever its spelling, and none for a repository without one', () => {
    expect(repoIconUrl(manifest, 'JasperFx/marten')).toBe(manifest['JasperFx/marten'])
    expect(repoIconUrl(manifest, 'jasperfx/MARTEN')).toBe(manifest['JasperFx/marten'])
    expect(repoIconUrl(manifest, 'JasperFx/weasel')).toBeNull()
    expect(repoIconUrl(manifest, null)).toBeNull()
  })

  it('loads the manifest, and keeps what it had when the server cannot answer', async () => {
    await loadRepoIcons((async () => ({ ok: true, json: async () => manifest })) as unknown as typeof fetch)
    expect(repoIcons.value).toEqual(manifest)
    await loadRepoIcons((async () => { throw new Error('down') }) as unknown as typeof fetch)
    expect(repoIcons.value).toEqual(manifest)
  })

  it('draws the icon only for a repository that has one, and nothing once the image fails', async () => {
    repoIcons.value = manifest
    expect(mount(RepoIcon, { props: { repository: 'JasperFx/weasel' } }).find('[data-test="repo-icon"]').exists()).toBe(false)

    const icon = mount(RepoIcon, { props: { repository: 'JasperFx/marten' } })
    expect(icon.find('img').attributes('src')).toBe(manifest['JasperFx/marten'])
    await icon.find('img').trigger('error')
    await nextTick()
    expect(icon.find('img').exists()).toBe(false)
  })
})
