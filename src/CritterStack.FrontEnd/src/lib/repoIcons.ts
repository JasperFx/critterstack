import { ref } from 'vue'

/**
 * Repository icons (a repository's own favicon, found by the server in its tree): slug to the URL to load it from.
 * Only repositories that have one are listed, so a repository with none costs no request and shows no broken image.
 */
export type RepoIconManifest = Record<string, string>

/** The icon URL for a repository, or null. Case never splits a repository. */
export function repoIconUrl(manifest: RepoIconManifest, repository: string | null | undefined): string | null {
  if (!repository) return null
  if (manifest[repository]) return manifest[repository]!
  const wanted = repository.toLowerCase()
  for (const [slug, url] of Object.entries(manifest)) if (slug.toLowerCase() === wanted) return url
  return null
}

/** The manifest every `RepoIcon` reads: loaded once by the app shell and refreshed every ten minutes. */
export const repoIcons = ref<RepoIconManifest>({})

export async function loadRepoIcons(fetchImpl: typeof fetch = fetch): Promise<RepoIconManifest> {
  try {
    const response = await fetchImpl('/api/repositories/icons')
    if (response.ok) repoIcons.value = (await response.json()) as RepoIconManifest
  } catch {
    // No server, or one predating icons: no icons, nothing else changes.
  }
  return repoIcons.value
}
