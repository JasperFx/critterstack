---
layout: home
# The splash's colours, scoped to this page: .vitepress/theme/splash.css (copied to the JasperFx website too)
pageClass: critterstack-home
title: critterstack
titleTemplate: The design-time surface for Critter Stack development
hero:
  name: critterstack
  text: Where the model, the work and the evidence live.
  tagline: Turn the work into a plan your agents can claim, close it on the test runs that prove it, and keep what they learn. One server, one MCP endpoint, free on your machine.
  image:
    src: /jasperfx-avatar.png
    alt: critterstack
  actions:
    - theme: brand
      text: Get started
      link: /guide/installation
    - theme: alt
      text: What is critterstack?
      link: /guide/
features:
  - title: Work as a cross-repo DAG
    details: A plan is a graph of GitHub issues, NuGet publishes and test-run gates across repositories. critterstack derives what is ready; nobody maintains a status column.
    link: /guide/plans
    linkText: Plans and nodes
  - title: Agents park, they don't poll
    details: await_dependencies, await_package_version and await_memories block until the fact changes. An agent waiting on an upstream publish costs one open request, not a loop.
    link: /reference/mcp-tools
    linkText: All 101 tools
  - title: Runs and evidence
    details: critterstack receives every Bobcat run sent its way, so a gate closes on a green run, agents read failures over MCP, and CI gets CTRF and JUnit exports.
    link: /guide/run-board
    linkText: Runs and evidence
  - title: Memory that outlives the session
    details: What one session learned the next one recalls, scoped to a session, a plan, a repository or everything, with full-text search over it.
    link: /reference/mcp-tools#memory
    linkText: The memory tools
  - title: The Event Model, joined to the work
    details: critterstack merges the halves your application and your specs push, flags one that looks stale, and keeps what the scaffolding tools could not decide, so a plan's slice cards point at the model, and draws it beside them.
    link: /guide/event-model
    linkText: The Event Model
  - title: Free, and on your machine
    details: dotnet tool install -g critterstack, then critterstack setup in your repository. MIT licensed, with no account to create; the server listens on localhost and serves the machine it runs on. It needs the .NET 11 runtime.
    link: /guide/installation
    linkText: Installation
---

<div class="critterstack-band">
  <div>
    <span class="critterstack-band-kicker">The stack</span>
    <div class="critterstack-band-title">Seven critters, one way of working.</div>
  </div>
  <div class="critterstack-critters">
    <span>Marten</span>
    <span>Wolverine</span>
    <span>Polecat</span>
    <span>Fisher</span>
    <span>Weasel</span>
    <span>Bobcat</span>
    <span class="is-self">critterstack</span>
  </div>
</div>
