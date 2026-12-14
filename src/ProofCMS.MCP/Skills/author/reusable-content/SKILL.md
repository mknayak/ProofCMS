---
name: reusable-content
description: Create shared content items, shared component instances and media under /data, and reuse them on pages by reference.
---
# Reusable content and media

Reusable items live under /data/{schema}/ and have no URL of their own. Pages use them by reference, so one
change updates every page that uses it (after approval).

## Create a reusable item
1. `find_similar` and `search_content` first. If something close exists, show where it is used (`where_used`) and offer to reuse it.
2. `propose_content` (site, optional schema and name): fitting schemas, where the item would live, and similar items.
3. Confirm the schema and name with the person, then `create_item` with `fields`. Add a `brief` (purpose, key_points)
   if you'll submit it; AI review scores against it.
4. Put it on a page with `edit_blocks` with `action=add` and `ref: "itm_..."`.

## Turn an existing block into a shared item
`edit_blocks` with `action=promote` with `block_id` and a `name`. The page then references the new item.
`edit_blocks` with `action=detach` does the reverse: the page gets its own inline copy.

## Media
1. Ask the person for alt text that describes the image (not "image of...").
2. `upload_media` with `file_name`, `content_base64` and `alt`. Images (JPEG, PNG, GIF, WebP, AVIF) and PDFs.
   To replace the file of an existing media item, pass `item`.
3. Use it in fields as `{ "image": { "ref": "itm_..." } }`. A ref may override `alt` for one use.

## Before changing a shared item
Run `where_used`. If live pages use it, tell the person which ones will change when the edit is approved.
