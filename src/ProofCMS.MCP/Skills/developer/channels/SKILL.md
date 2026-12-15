---
name: channels
description: Register a channel that renders the site's JSON, map components to renderers, and check every component can be rendered.
---
# Channels

A channel renders the site's published JSON (the built-in web channel, or an app, kiosk, email...).

1. `list_channels` (site) shows the channels and how each renders every component.
2. `register_channel` (site, key, name) to add or update one:
   - `preview_url_pattern` with `{json_url}`, `{url}`, `{version}`, `{site}` so approvers can preview drafts in it.
   - `components`: `[{ "component": "Gallery", "renderer": "Carousel", "fallback": "generic" }]`.
     For the built-in web channel, renderers and fallbacks are Hero, RichText, Carousel, Testimonial, Form, PostList, generic or hidden,
     plus any `components/{Type}.liquid` in the site's active theme (see the themes skill).
3. `validate_contract` (site) checks that every component allowed in a zone, or used on a live page, can be rendered
   (renderer or fallback) by every channel. Fix gaps before promoting schemas that add components.
