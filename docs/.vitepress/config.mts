import { defineConfig } from 'vitepress'

export default defineConfig({
  title: 'Stoat',
  description: 'The design-time surface for Critter Stack development: the model, the work it implies, and the evidence that closes it.',
  lang: 'en-US',
  cleanUrls: true,
  // Internal pages kept beside the site's assets but never published: the brand guide and the
  // release process. Design notes and research live in /research at the repository root.
  srcExclude: ['BRAND.md', 'publishing.md'],
  appearance: 'dark', // Nocturne is a dark system — light mode is not themed
  head: [
    ['link', { rel: 'icon', href: '/favicon.svg', type: 'image/svg+xml' }],
    ['link', { rel: 'preconnect', href: 'https://fonts.gstatic.com', crossorigin: '' }],
    ['link', { rel: 'stylesheet', href: 'https://fonts.googleapis.com/css2?family=Inter:wght@300;400;500;600&display=swap' }],
    ['meta', { name: 'theme-color', content: '#161826' }],
    ['meta', { property: 'og:type', content: 'website' }],
    ['meta', { property: 'og:site_name', content: 'Stoat' }],
    ['meta', { property: 'og:url', content: 'https://stoat.jasperfx.net/' }],
    ['meta', { property: 'og:title', content: 'Stoat' }],
    ['meta', { property: 'og:description', content: 'The design-time surface for Critter Stack development: the model, the work it implies, and the evidence that closes it.' }],
    // Social crawlers (Facebook, LinkedIn, X, Slack, Discord) reject SVG previews, so the card is a PNG.
    ['meta', { property: 'og:image', content: 'https://stoat.jasperfx.net/social-card.png' }],
    ['meta', { property: 'og:image:type', content: 'image/png' }],
    ['meta', { property: 'og:image:width', content: '1280' }],
    ['meta', { property: 'og:image:height', content: '640' }],
    ['meta', { property: 'og:image:alt', content: 'Stoat: the design-time surface for Critter Stack development.' }],
    ['meta', { name: 'twitter:card', content: 'summary_large_image' }],
    ['meta', { name: 'twitter:title', content: 'Stoat' }],
    ['meta', { name: 'twitter:description', content: 'The design-time surface for Critter Stack development: the model, the work it implies, and the evidence that closes it.' }],
    ['meta', { name: 'twitter:image', content: 'https://stoat.jasperfx.net/social-card.png' }]
  ],
  // localhost URLs are instructions to the reader, not links to check — the same rule
  // bobcat's site uses.
  ignoreDeadLinks: [/^https?:\/\/localhost/],
  themeConfig: {
    logo: '/mark.svg',
    siteTitle: 'Stoat',
    nav: [
      { text: 'Guide', link: '/guide/', activeMatch: '/guide/' },
      { text: 'Reference', link: '/reference/mcp-tools', activeMatch: '/reference/' },
      { text: 'Critter Stack', link: 'https://jasperfx.net' }
    ],
    sidebar: {
      '/guide/': [
        {
          text: 'Getting started',
          items: [
            { text: 'What is Stoat?', link: '/guide/' },
            { text: 'Installation', link: '/guide/installation' },
            { text: "An agent's first session", link: '/guide/first-agent' },
            { text: 'Configuration', link: '/guide/configuration' },
            { text: 'Release notes', link: '/guide/release-notes' }
          ]
        },
        {
          text: 'The surfaces',
          items: [
            { text: 'Plans and nodes', link: '/guide/plans' },
            { text: 'The chapter runner', link: '/guide/run-plan' },
            { text: 'Issues, PRs and reviews', link: '/guide/run-plan-issues' },
            { text: 'Gates in a run', link: '/guide/run-plan-gates' },
            { text: 'Running it day to day', link: '/guide/run-plan-operations' },
            { text: 'A lead agent as the worker', link: '/guide/lead-work-queue' },
            { text: "A person's controls", link: '/guide/people' },
            { text: 'Keyboard shortcuts', link: '/guide/keyboard' },
            { text: 'Running specs from the UI', link: '/guide/runner' },
            { text: 'The Event Model', link: '/guide/event-model' },
            { text: 'Runs and evidence', link: '/guide/run-board' }
          ]
        }
      ],
      '/reference/': [
        {
          text: 'Reference',
          items: [
            { text: 'MCP tools', link: '/reference/mcp-tools' },
            { text: 'REST API', link: '/reference/rest-api' },
            { text: 'Ports and wire contracts', link: '/reference/ports' }
          ]
        }
      ]
    },
    socialLinks: [
      { icon: 'github', link: 'https://github.com/JasperFx/stoat' }
    ],
    outline: { level: [2, 3], label: 'On this page' },
    editLink: {
      pattern: 'https://github.com/JasperFx/stoat/edit/main/docs/:path',
      text: 'Suggest a change'
    },
    footer: {
      message: 'Released under the MIT License.',
      copyright: 'Part of the Critter Stack · JasperFx'
    },
    search: { provider: 'local' }
  }
})
