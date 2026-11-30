/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** `bobcat ui`'s origin, for every run link (stoat#128). Defaults to http://localhost:5525. */
  readonly VITE_BOBCAT_URL?: string
}

interface ImportMeta {
  readonly env: ImportMetaEnv
}
