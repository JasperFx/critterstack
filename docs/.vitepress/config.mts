import { defineConfig } from 'vitepress'

export default defineConfig({
  title: 'critterstack',
  description: 'The design-time surface for Critter Stack development: the model, the work it implies, and the evidence that closes it.',
  lang: 'en-US',
  cleanUrls: true,
  // This config is for previewing the docs locally (`npm run docs`). The published docs are the JasperFx website's
  // copy at https://jasperfx.net/critterstack, made by its sync script from this folder.
  // Internal pages kept beside the site's assets but never published: the brand guide and the release process.
  srcExclude: ['BRAND.md', 'publishing.md'],
  appearance: 'dark', // Nocturne is a dark system — light mode is not themed
  head: [
    ['link', { rel: 'icon', href: '/jasperfx-avatar.png', type: 'image/png' }],
    ['link', { rel: 'preconnect', href: 'https://fonts.gstatic.com', crossorigin: '' }],
    ['link', { rel: 'stylesheet', href: 'https://fonts.googleapis.com/css2?family=Inter:wght@300;400;500;600&display=swap' }],
    ['meta', { name: 'theme-color', content: '#161826' }],
    ['meta', { property: 'og:type', content: 'website' }],
    ['meta', { property: 'og:site_name', content: 'critterstack' }],
    ['meta', { property: 'og:url', content: 'https://jasperfx.net/critterstack/' }],
    ['meta', { property: 'og:title', content: 'critterstack' }],
    ['meta', { property: 'og:description', content: 'The design-time surface for Critter Stack development: the model, the work it implies, and the evidence that closes it.' }],
    // Social crawlers (Facebook, LinkedIn, X, Slack, Discord) reject SVG previews, so the card is a PNG.
    ['meta', { property: 'og:image', content: 'https://jasperfx.net/jasperfx-banner.png' }],
    ['meta', { property: 'og:image:type', content: 'image/png' }],
    ['meta', { property: 'og:image:width', content: '1280' }],
    ['meta', { property: 'og:image:height', content: '640' }],
    ['meta', { property: 'og:image:alt', content: 'CritterStack: the design-time surface for Critter Stack development.' }],
    ['meta', { name: 'twitter:card', content: 'summary_large_image' }],
    ['meta', { name: 'twitter:title', content: 'critterstack' }],
    ['meta', { name: 'twitter:description', content: 'The design-time surface for Critter Stack development: the model, the work it implies, and the evidence that closes it.' }],
    ['meta', { name: 'twitter:image', content: 'https://jasperfx.net/jasperfx-banner.png' }]
  ],
  // localhost URLs are instructions to the reader, not links to check — the same rule
  // bobcat's site uses.
  ignoreDeadLinks: [/^https?:\/\/localhost/],
  themeConfig: {
    logo: '/jasperfx-avatar.png',
    siteTitle: 'critterstack',
    nav: [
      { text: 'Guide', link: '/guide/', activeMatch: '/guide/' },
      { text: 'Reference', link: '/reference/mcp-tools', activeMatch: '/reference/' },
      { text: 'Critter Stack', link: 'https://jasperfx.net' },
      { text: 'Support Plans', link: 'https://jasperfx.net/support-plans/' }
    ],
    sidebar: {
      '/guide/': [
        {
          text: 'Getting started',
          items: [
            { text: 'What is critterstack?', link: '/guide/' },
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
            { text: 'Working a plan with a supervising agent', link: '/guide/lead-work-queue' },
            { text: 'Gates', link: '/guide/gates' },
            { text: 'Reporting progress', link: '/guide/progress' },
            { text: "A person's controls", link: '/guide/people' },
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
            { text: 'Command line', link: '/reference/cli' },
            { text: 'REST API', link: '/reference/rest-api' },
            { text: 'Supervisor event stream', link: '/reference/events' },
            { text: 'Progress wire contract', link: '/reference/progress' },
            { text: 'Ports and wire contracts', link: '/reference/ports' }
          ]
        }
      ]
    },
    socialLinks: [
      { icon: 'github', link: 'https://github.com/JasperFx/critterstack' }
    ],
    outline: { level: [2, 3], label: 'On this page' },
    editLink: {
      pattern: 'https://github.com/JasperFx/critterstack/edit/main/docs/:path',
      text: 'Suggest a change'
    },
    footer: {
      message: 'Released under the MIT License.',
      copyright: 'Part of the Critter Stack · JasperFx'
    },
    search: { provider: 'local' }
  }
})
