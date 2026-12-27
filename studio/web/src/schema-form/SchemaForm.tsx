/**
 * The generated editor: a form drawn from a component's JSON Schema, following the widget table in the component model
 * design (phase 2). Labels come from x-ui.label (else the property name in sentence case), help from description,
 * order from x-ui.order. Fields with x-when show only while their condition holds.
 */
import { useContext, useEffect, useRef, useState, type ReactNode } from "react";
import { AssistContext } from "./assist";
import "./schema-form.css";
import { isMultiline } from "./layout";
import { CHOICES, TYPE_PROPERTY, componentKeys, formatOf, isActive, linkProblem, type JObj, type Problem } from "./validate";
import { cleanTree, escapeHtml, parseHtml, serialize, toEditorHtml, type RawNode } from "./richText";

/** Finds items for the media and item pickers: Studio uses /api/search, the MCP app calls search_content through its host. */
export type SearchFn = (query: string, opts: { site: string; kind?: string; schema?: string }) => Promise<SearchHit[]>;
export type SearchHit = { itemId: string; title?: string | null; path: string; url?: string | null; schema?: string | null;
  /** A small picture for a media item (Studio's media library gives one). */
  thumb?: string | null; note?: string | null };
/**
 * Lists every item a picker could choose (all images, every Author), so it can show names and thumbnails instead of ids.
 * Null when the host can't list them (or there are too many): the picker falls back to search.
 */
export type BrowseFn = (opts: { site: string; kind?: string; schema?: string }) => Promise<SearchHit[] | null>;
/** Uploads a file from the image picker and hands back the new media item. */
export type UploadFn = (file: File, opts: { site: string; schema?: string; alt?: string }) => Promise<SearchHit>;

type Ctx = { site: string; errors: Problem[]; readOnly?: boolean; search: SearchFn; browse?: BrowseFn; upload?: UploadFn };
const isObj = (v: unknown): v is JObj => typeof v === "object" && v !== null && !Array.isArray(v);

export function sentenceCase(name: string): string {
  const s = name.replace(/_/g, " ").replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase().trim();
  return s.charAt(0).toUpperCase() + s.slice(1);
}
const labelOf = (name: string, p: JObj) => (isObj(p["x-ui"]) && typeof p["x-ui"].label === "string" ? p["x-ui"].label : sentenceCase(name));
const ui = (p: JObj, k: string) => (isObj(p["x-ui"]) ? p["x-ui"][k] : undefined);

/**
 * Properties in display order (x-ui.order first, then required fields, then the rest as declared), without any the caller hides.
 * Required fields come first because a stored schema can come back with its properties reordered.
 */
function orderedProps(schema: JObj, hide: string[]): Array<[string, JObj]> {
  const required: string[] = Array.isArray(schema.required) ? schema.required : [];
  const props = Object.entries(isObj(schema.properties) ? (schema.properties as Record<string, JObj>) : {}).filter(([k, p]) => isObj(p) && !hide.includes(k));
  const rank = ([k, p]: [string, JObj], i: number) =>
    typeof ui(p, "order") === "number" ? ui(p, "order") as number : (required.includes(k) ? 1e6 : 2e6) + i;
  return props.map((e, i) => ({ e, o: rank(e, i) })).sort((a, b) => a.o - b.o).map((x) => x.e);
}

/** lock names top-level fields shown but not editable (a media item's file address and size, set by the upload). */
export function SchemaForm({ schema, value, onChange, site, errors, search, browse, upload, hide = [], lock = [], readOnly }: {
  schema: JObj; value: JObj; onChange: (v: JObj) => void; site: string; errors: Problem[]; search: SearchFn; browse?: BrowseFn; upload?: UploadFn;
  hide?: string[]; lock?: string[]; readOnly?: boolean;
}) {
  const ctx: Ctx = { site, errors, readOnly, search, browse, upload };
  return <div className="sform"><ObjectFields path="$" schema={schema} value={value} onChange={onChange} ctx={ctx} hide={hide} lock={lock} /></div>;
}

function Errors({ ctx, path }: { ctx: Ctx; path: string }) {
  const list = ctx.errors.filter((e) => e.path === path);
  if (!list.length) return null;
  return <>{list.map((e, i) => <div key={i} className="ferr" role="alert">{e.message.charAt(0).toUpperCase() + e.message.slice(1)}</div>)}</>;
}
const hasError = (ctx: Ctx, path: string) => ctx.errors.some((e) => e.path === path);
const hasErrorWithin = (ctx: Ctx, path: string) => ctx.errors.some((e) => e.path === path || e.path.startsWith(path + ".") || e.path.startsWith(path + "["));

function ObjectFields({ path, schema, value, onChange, ctx, hide = [], lock = [] }: {
  path: string; schema: JObj; value: JObj; onChange: (v: JObj) => void; ctx: Ctx; hide?: string[]; lock?: string[];
}) {
  const required: string[] = Array.isArray(schema.required) ? schema.required : [];
  const set = (k: string, v: unknown) => {
    const next = { ...value };
    if (v === undefined) delete next[k]; else next[k] = v;
    onChange(next);
  };
  // Fields no schema property explains (old data, a renamed field) are shown so they can be removed; Save would refuse them.
  const known = isObj(schema.properties) ? Object.keys(schema.properties) : [];
  const unknown = schema.additionalProperties === true ? [] : Object.keys(value).filter((k) => !known.includes(k) && k !== TYPE_PROPERTY && !hide.includes(k));
  return (
    <>
      <Errors ctx={ctx} path={`${path}.${TYPE_PROPERTY}`} />
      {orderedProps(schema, hide).map(([name, p]) => isActive(p, value) && (
        <Field key={name} path={`${path}.${name}`} name={name} prop={p} value={value[name]} required={required.includes(name)}
          onChange={(v) => set(name, v)} ctx={lock.includes(name) || p.readOnly === true ? { ...ctx, readOnly: true } : ctx} />
      ))}
      {unknown.map((k) => (
        <div key={k} className="ffield">
          <div className="flabel">{sentenceCase(k)} <span className="meta">not in this schema</span></div>
          <code className="small">{JSON.stringify(value[k]).slice(0, 120)}</code>
          {!ctx.readOnly && <button className="btn ghost sm" onClick={() => set(k, undefined)}>Remove</button>}
          <Errors ctx={ctx} path={`${path}.${k}`} />
        </div>
      ))}
    </>
  );
}

function Field({ path, name, prop, value, required, onChange, ctx }: {
  path: string; name: string; prop: JObj; value: any; required: boolean; onChange: (v: any) => void; ctx: Ctx;
}) {
  const label = labelOf(name, prop);
  const help: string | undefined = typeof prop.description === "string" ? prop.description : ui(prop, "help");
  const id = "f" + path.replace(/[^a-zA-Z0-9]/g, "_");

  // Groups: a nested component, a choice of components, a list.
  if (!isObj(prop["x-ref"]) && (isObj(prop[CHOICES]) || prop.type === "object" || prop.type === "array")) {
    return (
      <Group label={label} help={help} required={required} open={hasErrorWithin(ctx, path) || prop.type === "array"} invalid={hasErrorWithin(ctx, path)}
        summary={summaryOf(prop, value)}>
        {isObj(prop[CHOICES]) ? <ChoiceEditor path={path} prop={prop} value={value} onChange={onChange} ctx={ctx} />
          : prop.type === "object" ? <ObjectFields path={path} schema={prop} value={isObj(value) ? value : {}} onChange={(v) => onChange(Object.keys(v).length ? v : undefined)} ctx={ctx} />
          : <ListEditor path={path} prop={prop} value={Array.isArray(value) ? value : []} onChange={(v) => onChange(v.length ? v : undefined)} ctx={ctx} />}
        <Errors ctx={ctx} path={path} />
      </Group>
    );
  }
  return (
    <div className={`ffield ${hasError(ctx, path) ? "invalid" : ""} ${isWide(prop) ? "wide" : ""}`}>
      <div className="flabel-row">
        <label className="flabel" htmlFor={id}>{label}{required && <span className="req" aria-label="required"> *</span>}</label>
        {help && <span className="fhelp" title={help}>{help}</span>}
      </div>
      <Widget id={id} prop={prop} value={value} onChange={onChange} ctx={ctx} required={required} />
      <Assist prop={prop} label={label} value={value} onChange={onChange} ctx={ctx} />
      <Errors ctx={ctx} path={path} />
    </div>
  );
}

/** The provider's helper (AI writing in Studio) under a long text field: rich text, or plain text that takes more than one line. */
function Assist({ prop, label, value, onChange, ctx }: { prop: JObj; label: string; value: any; onChange: (v: any) => void; ctx: Ctx }) {
  const render = useContext(AssistContext);
  if (!render || ctx.readOnly || prop.type !== "string" || Array.isArray(prop.enum) || isObj(prop["x-ref"])) return null;
  const fmt = formatOf(prop);
  if (fmt !== "rich" && !(fmt === "plain" && isMultiline(prop) && !prop.format)) return null;
  return <>{render({ label, value: typeof value === "string" ? value : "", apply: (t) => onChange(t === "" ? undefined : t), rich: fmt === "rich" })}</>;
}

function summaryOf(prop: JObj, value: any): string {
  if (Array.isArray(value)) return `${value.length} ${value.length === 1 ? "item" : "items"}`;
  if (!isObj(value)) return "Empty";
  const named = ["label", "title", "name", "heading", "text"].find((k) => typeof value[k] === "string" && value[k].trim());
  const first: [string, unknown] | undefined = named ? [named, value[named]]
    : Object.entries(value).find(([k, v]) => k !== TYPE_PROPERTY && typeof v === "string" && v.trim());
  return (isObj(prop[CHOICES]) && value[TYPE_PROPERTY] ? value[TYPE_PROPERTY] + ": " : "") + (first ? String(first[1]).slice(0, 60) : "");
}

function Group({ label, help, required, open, invalid, summary, children }: {
  label: string; help?: string; required: boolean; open: boolean; invalid: boolean; summary: string; children: ReactNode;
}) {
  const [shown, setShown] = useState(open);
  useEffect(() => { if (open) setShown(true); }, [open]);
  return (
    <fieldset className={`fgroup ${invalid ? "invalid" : ""}`}>
      <legend>
        <button type="button" className="fgtoggle" aria-expanded={shown} onClick={() => setShown(!shown)}>
          <span className="caret">{shown ? "▾" : "▸"}</span> {label}{required && <span className="req"> *</span>}
          {!shown && summary && <span className="meta"> · {summary}</span>}
        </button>
      </legend>
      {shown && <div className="fgbody">{help && <div className="fhelp">{help}</div>}{children}</div>}
    </fieldset>
  );
}

// ---- Single-value widgets

function Widget({ id, prop, value, onChange, ctx, required }: { id: string; prop: JObj; value: any; onChange: (v: any) => void; ctx: Ctx; required: boolean }) {
  const ro = ctx.readOnly;
  const placeholder: string | undefined = ui(prop, "placeholder");
  if (isObj(prop["x-ref"])) return <RefPicker id={id} kind={prop["x-ref"].kind} schemaKey={prop["x-ref"].schema} value={value} onChange={onChange} ctx={ctx} />;
  if (Array.isArray(prop.enum)) {
    const opts = prop.enum as Array<string | number>;
    const segmented = ui(prop, "widget") === "segmented" || (ui(prop, "widget") !== "select" && opts.length <= 4);
    if (segmented) return (
      <div className="seg sm" role="radiogroup" id={id}>
        {opts.map((o) => <button key={String(o)} type="button" role="radio" aria-checked={value === o} className={value === o ? "on" : ""} disabled={ro}
          onClick={() => onChange(value === o && !required ? undefined : o)}>{sentenceCase(String(o))}</button>)}
      </div>
    );
    return (
      <select id={id} value={value === undefined ? "" : String(value)} disabled={ro}
        onChange={(e) => onChange(e.target.value === "" ? undefined : opts.find((o) => String(o) === e.target.value))}>
        <option value="">{required ? "Choose…" : "None"}</option>
        {opts.map((o) => <option key={String(o)} value={String(o)}>{sentenceCase(String(o))}</option>)}
      </select>
    );
  }
  switch (prop.type) {
    case "boolean":
      return <label className="ftoggle"><input id={id} type="checkbox" checked={value === true} disabled={ro} onChange={(e) => onChange(e.target.checked ? true : undefined)} /> {value ? "On" : "Off"}</label>;
    case "integer":
    case "number":
      return <input id={id} type="number" className="fnum" value={value ?? ""} disabled={ro} min={prop.minimum} max={prop.maximum} step={prop.type === "integer" ? 1 : "any"}
        onChange={(e) => onChange(e.target.value === "" ? undefined : Number(e.target.value))} />;
  }
  const str = typeof value === "string" ? value : "";
  const set = (s: string) => onChange(s === "" ? undefined : s);
  const fmt = formatOf(prop);
  if (fmt === "rich") return <RichText id={id} value={str} onChange={set} max={prop.maxLength} readOnly={ro} />;
  if (fmt === "link") {
    const problem = str ? linkProblem(str) : null;
    return (
      <>
        <input id={id} type="text" inputMode="url" value={str} disabled={ro} placeholder={placeholder ?? "https://…, /path, #anchor or mailto:"} onChange={(e) => set(e.target.value)} />
        {problem && <div className="fwarn">This link {problem}</div>}
      </>
    );
  }
  if (fmt === "code") {
    const max: number | undefined = typeof prop.maxLength === "number" ? prop.maxLength : undefined;
    return (
      <>
        <textarea id={id} className="fcode" spellCheck={false} rows={Math.min(20, Math.max(4, str.split("\n").length + 1))} value={str} disabled={ro}
          placeholder={placeholder} onChange={(e) => set(e.target.value)} />
        {max !== undefined && <Counter n={str.length} max={max} />}
      </>
    );
  }
  if (prop.format === "date") return <input id={id} type="date" value={str} disabled={ro} onChange={(e) => set(e.target.value)} />;
  if (prop.format === "email") return <input id={id} type="email" value={str} disabled={ro} placeholder={placeholder} onChange={(e) => set(e.target.value)} />;
  const max: number | undefined = typeof prop.maxLength === "number" ? prop.maxLength : undefined;
  const long = isMultiline(prop);
  return (
    <>
      {long ? <textarea id={id} rows={Math.min(8, Math.max(2, Math.ceil(str.length / 70)))} value={str} disabled={ro} placeholder={placeholder} onChange={(e) => set(e.target.value)} />
        : <input id={id} type="text" value={str} disabled={ro} placeholder={placeholder ?? (prop.format === "date-time" ? "2026-12-31T09:00:00+08:00" : undefined)} onChange={(e) => set(e.target.value)} />}
      {max !== undefined && <Counter n={str.length} max={max} />}
    </>
  );
}

/** Fields that take a whole row when an item's fields sit side by side. */
function isWide(prop: JObj): boolean {
  if (isObj(prop["x-ref"])) return true;
  if (prop.type && prop.type !== "string") return false;
  if (Array.isArray(prop.enum)) return false;
  const fmt = formatOf(prop);
  return fmt === "rich" || fmt === "code" || fmt === "link" || isMultiline(prop);
}

/** Shown only once the text nears its limit, so short fields stay one line tall. */
function Counter({ n, max }: { n: number; max: number }) {
  if (n < max * 0.8) return null;
  return <div className={`fcount ${n > max ? "over" : ""}`}>{n} / {max}</div>;
}

/**
 * Rich text, edited as formatted text: headings, lists, bold, italic, links, quotes and code, with nothing to learn. What the
 * author types is saved as the allowed HTML tags (richText.ts cleans it, so it always passes the server's check). A Markdown value
 * opens formatted too and stays as it was until it's edited. "Source" shows the stored text for anyone who'd rather type it.
 */
function RichText({ id, value, onChange, max, readOnly }: { id: string; value: string; onChange: (s: string) => void; max?: number; readOnly?: boolean }) {
  const ref = useRef<HTMLDivElement>(null);
  const emitted = useRef<string | null>(null);
  const saved = useRef<Range | null>(null);
  const [source, setSource] = useState(false);
  const [link, setLink] = useState<string | null>(null);
  const [state, setState] = useState<Record<string, boolean>>({});

  // Fill the editor when the value comes from outside (opened, undone, saved); never while the author's own typing echoes back.
  useEffect(() => {
    const el = ref.current;
    if (!el || source || value === emitted.current) return;
    el.innerHTML = toEditorHtml(value);
    emitted.current = value;
  }, [value, source]);

  const emit = () => {
    const el = ref.current; if (!el) return;
    const html = serialize(cleanTree(readDom(el)));
    emitted.current = html;
    onChange(html);
  };
  const refresh = () => {
    const q = (c: string) => { try { return document.queryCommandState(c); } catch { return false; } };
    const block = (() => { try { return String(document.queryCommandValue("formatBlock")).toLowerCase(); } catch { return ""; } })();
    setState({ bold: q("bold"), italic: q("italic"), ul: q("insertUnorderedList"), ol: q("insertOrderedList"), h2: block === "h2", h3: block === "h3", quote: block === "blockquote", pre: block === "pre" });
  };
  const keep = () => { const sel = getSelection(); if (sel && sel.rangeCount && ref.current?.contains(sel.anchorNode)) saved.current = sel.getRangeAt(0).cloneRange(); };
  const restore = () => {
    const el = ref.current; if (!el) return;
    el.focus();
    if (saved.current) { const sel = getSelection(); sel?.removeAllRanges(); sel?.addRange(saved.current); }
  };
  const run = (cmd: string, arg?: string) => {
    restore();
    try { document.execCommand("defaultParagraphSeparator", false, "p"); } catch { /* older browsers */ }
    document.execCommand(cmd, false, arg);
    emit(); refresh(); keep();
  };
  const block = (tag: string) => {
    let current = "";
    try { current = String(document.queryCommandValue("formatBlock")).toLowerCase(); } catch { /* ignore */ }
    run("formatBlock", `<${current === tag ? "p" : tag}>`);
  };
  const code = () => {
    restore();
    const sel = getSelection();
    if (!sel || !sel.rangeCount || sel.isCollapsed) return;
    const range = sel.getRangeAt(0);
    const inside = (range.commonAncestorContainer instanceof Element ? range.commonAncestorContainer : range.commonAncestorContainer.parentElement)?.closest("code");
    if (inside && ref.current?.contains(inside)) inside.replaceWith(...Array.from(inside.childNodes));
    else { const c = document.createElement("code"); c.appendChild(range.extractContents()); range.insertNode(c); }
    emit(); keep();
  };
  const applyLink = () => {
    const href = (link ?? "").trim();
    setLink(null);
    if (!href) { run("unlink"); return; }
    if (linkProblem(href)) return;
    run("createLink", href);
  };
  const onPaste = (e: { clipboardData: DataTransfer; preventDefault: () => void }) => {
    // Pasted pages bring their own markup; keep the words and the structure rich text allows, nothing else.
    const html = e.clipboardData.getData("text/html");
    const text = e.clipboardData.getData("text/plain");
    e.preventDefault();
    const clean = html ? serialize(cleanTree(parseHtml(html))) : text.split(/\n{2,}/).map((p) => `<p>${escapeHtml(p).replace(/\n/g, "<br>")}</p>`).join("");
    document.execCommand("insertHTML", false, clean);
    emit();
  };

  const btn = (label: ReactNode, title: string, on: boolean | undefined, act: () => void) => (
    <button type="button" title={title} aria-label={title} aria-pressed={!!on} className={on ? "on" : ""}
      onMouseDown={(e) => e.preventDefault()} onClick={act}>{label}</button>
  );
  const linkErr = link ? linkProblem(link.trim()) : null;
  return (
    <div className="frich">
      {!readOnly && (
        <div className="frich-bar" role="toolbar" aria-label="Formatting">
          {!source && <>
            {btn("H2", "Heading", state.h2, () => block("h2"))}
            {btn("H3", "Subheading", state.h3, () => block("h3"))}
            {btn(<b>B</b>, "Bold", state.bold, () => run("bold"))}
            {btn(<i>I</i>, "Italic", state.italic, () => run("italic"))}
            {btn("•", "Bulleted list", state.ul, () => run("insertUnorderedList"))}
            {btn("1.", "Numbered list", state.ol, () => run("insertOrderedList"))}
            {btn("“", "Quote", state.quote, () => block("blockquote"))}
            {btn("Link", "Link", false, () => { keep(); const a = getSelection()?.anchorNode?.parentElement?.closest("a"); setLink(a?.getAttribute("href") ?? "https://"); })}
            {btn("</>", "Code", false, code)}
            {btn("{ }", "Code block", state.pre, () => block("pre"))}
          </>}
          <span className="frich-sp" />
          <button type="button" className={source ? "on" : ""} aria-pressed={source} title="See and edit the stored text"
            onClick={() => { setSource(!source); emitted.current = null; }}>{source ? "Formatted" : "Source"}</button>
        </div>
      )}
      {link !== null && (
        <div className="frich-link">
          <input type="text" inputMode="url" autoFocus value={link} aria-label="Link address" placeholder="https://…, /path or #anchor"
            onChange={(e) => setLink(e.target.value)}
            onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); applyLink(); } if (e.key === "Escape") setLink(null); }} />
          <button type="button" className="btn ghost sm" disabled={!!linkErr && !!link.trim()} onClick={applyLink}>{link.trim() ? "Apply" : "Remove link"}</button>
          <button type="button" className="btn ghost sm" onClick={() => setLink(null)}>Cancel</button>
          {linkErr && link.trim() && <span className="fwarn">This link {linkErr}</span>}
        </div>
      )}
      {source
        ? <textarea id={id} className="frich-source" spellCheck={false} rows={Math.min(18, Math.max(6, value.split("\n").length + 2))} value={value} disabled={readOnly}
            onChange={(e) => onChange(e.target.value)} />
        : <div id={id} ref={ref} className="frich-edit" role="textbox" aria-multiline="true" contentEditable={!readOnly} suppressContentEditableWarning
            onFocus={() => { try { document.execCommand("defaultParagraphSeparator", false, "p"); } catch { /* older browsers */ } }}
            onInput={emit} onPaste={readOnly ? undefined : onPaste} onKeyUp={() => { refresh(); keep(); }} onMouseUp={() => { refresh(); keep(); }}
            onBlur={keep} />}
      {max !== undefined && <Counter n={value.length} max={max} />}
    </div>
  );
}

/** The editor's content as plain nodes for richText.ts to clean. */
function readDom(el: Node): RawNode[] {
  return Array.from(el.childNodes).flatMap((n): RawNode[] => {
    if (n.nodeType === Node.TEXT_NODE) return [{ text: n.textContent ?? "" }];
    if (n.nodeType !== Node.ELEMENT_NODE) return [];
    const e = n as Element;
    return [{ tag: e.tagName.toLowerCase(), href: e.getAttribute("href"), children: readDom(e) }];
  });
}

/**
 * A reference to a media file, page or content item. Where the host can list the choices: images show as a grid of
 * thumbnails to filter, pick or upload into, and other items (an Author, a Series) as a drop-down of names. Otherwise,
 * and for pages, search_content narrowed to the kind (and schema) the field takes.
 */
function RefPicker({ id, kind, schemaKey, value, onChange, ctx }: {
  id: string; kind?: string; schemaKey?: string; value: any; onChange: (v: any) => void; ctx: Ctx;
}) {
  const current: string | undefined = isObj(value) && typeof value.ref === "string" ? value.ref : undefined;
  const [q, setQ] = useState("");
  const [hits, setHits] = useState<SearchHit[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState("");
  const [label, setLabel] = useState<string>("");
  const [options, setOptions] = useState<SearchHit[] | null | undefined>(undefined); // undefined: loading; null: can't list, so search
  const [open, setOpen] = useState(false);
  const [loads, setLoads] = useState(0);
  useEffect(() => { setLabel(""); }, [current]);
  useEffect(() => {
    if (!ctx.browse || kind === "page") { setOptions(null); return; }
    let live = true;
    ctx.browse({ site: ctx.site, kind, schema: schemaKey }).then((o) => { if (live) setOptions(o && o.length <= 500 ? o : null); }, () => { if (live) setOptions(null); });
    return () => { live = false; };
  }, [ctx.browse, ctx.site, kind, schemaKey, loads]);
  const search = async () => {
    if (!q.trim()) return;
    setBusy(true); setErr("");
    try { setHits(await ctx.search(q, { site: ctx.site, kind, schema: schemaKey })); }
    catch (e) { setErr((e as Error).message); }
    finally { setBusy(false); }
  };
  const chosen = current ? options?.find((o) => o.itemId === current) : undefined;
  const name = chosen?.title || label || current;
  const what = kind === "media" ? "media" : kind === "page" ? "pages" : "content";

  // Media with a list: the chosen picture, then a grid to pick from.
  if (kind === "media" && options) {
    return (
      <div className="fref" id={id}>
        <div className="fref-cur">
          {current ? <><RefThumb hit={chosen} /><span className="fref-name">{name}{chosen?.note ? <small className="meta"> · {chosen.note}</small> : null}</span></>
            : <span className="muted">No image chosen</span>}
          {!ctx.readOnly && <button type="button" className="btn ghost sm" aria-expanded={open} onClick={() => setOpen(!open)}>{open ? "Close" : current ? "Change" : "Choose image"}</button>}
          {!ctx.readOnly && current && <button type="button" className="btn ghost sm" onClick={() => onChange(undefined)}>Clear</button>}
        </div>
        {open && <MediaGrid options={options} current={current} ctx={ctx} schemaKey={schemaKey}
          onPick={(h) => { onChange({ ref: h.itemId }); setLabel(h.title || h.path); setOpen(false); }}
          onUploaded={(h) => { onChange({ ref: h.itemId }); setLabel(h.title || h.path); setOpen(false); setLoads((n) => n + 1); }} />}
      </div>
    );
  }

  // Other items with a list: a drop-down of names.
  if (kind !== "media" && options) {
    const sorted = [...options].sort((a, b) => (a.title || a.path).localeCompare(b.title || b.path));
    return (
      <div className="fref" id={id}>
        <select id={`${id}-pick`} aria-label={`Choose ${schemaKey ?? "an item"}`} value={current ?? ""} disabled={ctx.readOnly}
          onChange={(e) => onChange(e.target.value ? { ref: e.target.value } : undefined)}>
          <option value="">{sorted.length ? "Nothing chosen" : `No ${schemaKey ?? "items"} yet`}</option>
          {current && !chosen && <option value={current}>{label || "The item chosen before (not found)"}</option>}
          {sorted.map((o) => <option key={o.itemId} value={o.itemId}>{o.title || o.path}{o.note ? ` (${o.note})` : ""}</option>)}
        </select>
      </div>
    );
  }

  return (
    <div className="fref" id={id}>
      <div className="fref-cur">
        {current ? <><span>{options === undefined ? "Loading…" : name}</span>{!ctx.readOnly && <button type="button" className="btn ghost sm" onClick={() => onChange(undefined)}>Clear</button>}</>
          : <span className="muted">Nothing chosen</span>}
      </div>
      {!ctx.readOnly && (
        <div className="fref-search">
          <input type="search" value={q} placeholder={`Search ${what}${schemaKey ? ` (${schemaKey})` : ""}`} aria-label={`Search ${what}`}
            onChange={(e) => setQ(e.target.value)} onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); void search(); } }} />
          <button type="button" className="btn ghost sm" disabled={busy || !q.trim()} onClick={() => void search()}>{busy ? "Searching…" : "Search"}</button>
        </div>
      )}
      {err && <div className="ferr">{err}</div>}
      {hits && (
        <ul className="fref-hits">
          {hits.length === 0 && <li className="muted small">No matches.</li>}
          {uniqueHits(hits).slice(0, 8).map((h) => (
            <li key={h.itemId}>
              <button type="button" onClick={() => { onChange({ ref: h.itemId }); setLabel(h.title || h.path); setHits(null); setQ(""); }}>
                <b>{h.title || h.path}</b> <span className="meta">{h.url ?? h.path}{h.schema ? ` · ${h.schema}` : ""}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function RefThumb({ hit, size = 48 }: { hit?: SearchHit; size?: number }) {
  const [broken, setBroken] = useState(false);
  if (!hit?.thumb || broken) return <span className="fref-thumb file" style={{ width: size, height: size }} aria-hidden>{/\.pdf/i.test(hit?.thumb ?? hit?.path ?? "") ? "PDF" : "File"}</span>;
  return <img className="fref-thumb" src={hit.thumb} alt="" width={size} height={size} loading="lazy" onError={() => setBroken(true)} />;
}

/** Every image to pick from, filtered by name, alt text or folder as you type, with Upload for a new one. */
function MediaGrid({ options, current, ctx, schemaKey, onPick, onUploaded }: {
  options: SearchHit[]; current?: string; ctx: Ctx; schemaKey?: string; onPick: (h: SearchHit) => void; onUploaded: (h: SearchHit) => void;
}) {
  const [filter, setFilter] = useState("");
  const [file, setFile] = useState<File | null>(null);
  const [alt, setAlt] = useState("");
  const [busy, setBusy] = useState(false);
  const [err, setErr] = useState("");
  const words = filter.toLowerCase().split(/\s+/).filter(Boolean);
  const shown = options.filter((o) => { const hay = `${o.title ?? ""} ${o.path} ${o.note ?? ""}`.toLowerCase(); return words.every((w) => hay.includes(w)); });
  const upload = async () => {
    if (!file || !ctx.upload) return;
    setBusy(true); setErr("");
    try { onUploaded(await ctx.upload(file, { site: ctx.site, schema: schemaKey, alt: alt.trim() || undefined })); }
    catch (e) { setErr((e as Error).message); }
    finally { setBusy(false); }
  };
  return (
    <div className="fmedia">
      <input type="search" value={filter} autoFocus placeholder={`Filter ${options.length} image${options.length === 1 ? "" : "s"} by name or folder`} aria-label="Filter images"
        onChange={(e) => setFilter(e.target.value)} />
      <div className="fmedia-grid" role="listbox" aria-label="Images">
        {shown.slice(0, 120).map((o) => (
          <button key={o.itemId} type="button" role="option" aria-selected={o.itemId === current} className={o.itemId === current ? "on" : ""}
            title={`${o.title || o.path}${o.note ? ` · ${o.note}` : ""}`} onClick={() => onPick(o)}>
            <RefThumb hit={o} size={88} /><span>{o.title || o.path}</span>
          </button>
        ))}
        {shown.length === 0 && <p className="muted small">{options.length ? "No image matches that." : "No images yet."}</p>}
      </div>
      {shown.length > 120 && <p className="meta">Showing 120 of {shown.length}. Type to narrow it down.</p>}
      {ctx.upload && (
        <div className="fmedia-up">
          <input type="file" aria-label="Upload a new image" accept="image/jpeg,image/png,image/gif,image/webp,image/avif,application/pdf"
            onChange={(e) => { setFile(e.target.files?.[0] ?? null); setErr(""); }} />
          <input type="text" aria-label="Alt text" placeholder="Alt text: what the image shows" value={alt} onChange={(e) => setAlt(e.target.value)} />
          <button type="button" className="btn ghost sm" disabled={!file || busy} onClick={() => void upload()}>{busy ? "Uploading…" : "Upload and use"}</button>
        </div>
      )}
      {err && <div className="ferr">{err}</div>}
    </div>
  );
}
const uniqueHits = (hits: SearchHit[]) => hits.filter((h, i) => hits.findIndex((x) => x.itemId === h.itemId) === i);

// ---- Choices and lists

/** One slot that takes one of several components: a picker for the type, then that component's fields. */
function ChoiceEditor({ path, prop, value, onChange, ctx }: { path: string; prop: JObj; value: any; onChange: (v: any) => void; ctx: Ctx }) {
  const choices = prop[CHOICES] as Record<string, JObj>;
  const names = Object.keys(choices).length ? Object.keys(choices) : componentKeys(prop);
  const obj: JObj = isObj(value) ? value : {};
  const chosen: string | undefined = obj[TYPE_PROPERTY];
  return (
    <>
      <div className="ffield">
        <label className="flabel">Type</label>
        <select value={chosen ?? ""} disabled={ctx.readOnly} onChange={(e) => onChange(e.target.value ? { [TYPE_PROPERTY]: e.target.value } : undefined)}>
          <option value="">Choose…</option>
          {names.map((n) => <option key={n} value={n}>{n}</option>)}
        </select>
      </div>
      {chosen && isObj(choices[chosen]) && (
        <ObjectFields path={path} schema={choices[chosen]} value={obj} onChange={(v) => onChange({ ...v, [TYPE_PROPERTY]: chosen })} ctx={ctx} hide={[TYPE_PROPERTY]} />
      )}
    </>
  );
}

function blankFor(items: JObj, component?: string): any {
  if (component) return { [TYPE_PROPERTY]: component };
  if (items.type === "object" || isObj(items.properties)) return {};
  if (items.type === "boolean") return false;
  if (items.type === "integer" || items.type === "number") return typeof items.minimum === "number" ? items.minimum : 0;
  if (Array.isArray(items.enum)) return items.enum[0];
  return "";
}

/** A repeatable list: add, remove, move up or down (or drag), collapse each item. A list of several components adds by type. */
function ListEditor({ path, prop, value, onChange, ctx }: { path: string; prop: JObj; value: any[]; onChange: (v: any[]) => void; ctx: Ctx }) {
  const items: JObj = isObj(prop.items) ? prop.items : {};
  const choices: Record<string, JObj> | null = isObj(items[CHOICES]) ? items[CHOICES] : null;
  const max: number | undefined = prop.maxItems, min: number | undefined = prop.minItems;
  const [drag, setDrag] = useState<number | null>(null);
  const move = (from: number, to: number) => {
    if (to < 0 || to >= value.length || from === to) return;
    const next = [...value]; const [x] = next.splice(from, 1); next.splice(to, 0, x); onChange(next);
  };
  const full = max !== undefined && value.length >= max;
  const ro = ctx.readOnly;
  return (
    <div className="flist">
      {value.length === 0 && <div className="muted small">No items yet.{min ? ` Needs at least ${min}.` : ""}</div>}
      {value.map((v, i) => {
        const ipath = `${path}[${i}]`;
        const name = choices && isObj(v) ? v[TYPE_PROPERTY] ?? "Item" : `Item ${i + 1}`;
        const objectItem = !!choices || items.type === "object" || isObj(items.properties);
        return (
          <div key={i} className={`flist-item ${drag === i ? "dragging" : ""}`} draggable={!ro}
            onDragStart={() => setDrag(i)} onDragEnd={() => setDrag(null)}
            onDragOver={(e) => { if (drag !== null) e.preventDefault(); }} onDrop={(e) => { e.preventDefault(); if (drag !== null) move(drag, i); setDrag(null); }}>
            <div className="flist-head">
              {!ro && <span className="grip" title="Drag to reorder" aria-hidden>⋮⋮</span>}
              <span className="grow small"><b>{choices ? name : `${i + 1}.`}</b> <span className="muted">{objectItem ? summaryOf(items, v).replace(/^[^:]+: /, "") : ""}</span></span>
              {!ro && <>
                <button type="button" className="icon-btn" aria-label={`Move item ${i + 1} up`} disabled={i === 0} onClick={() => move(i, i - 1)}>↑</button>
                <button type="button" className="icon-btn" aria-label={`Move item ${i + 1} down`} disabled={i === value.length - 1} onClick={() => move(i, i + 1)}>↓</button>
                <button type="button" className="icon-btn" aria-label={`Remove item ${i + 1}`} onClick={() => onChange(value.filter((_, j) => j !== i))}>✕</button>
              </>}
            </div>
            {objectItem ? (
              <CollapsibleItem open={hasErrorWithin(ctx, ipath) || !summaryOf(items, v) || summaryOf(items, v) === "Empty"}>
                {choices ? (isObj(choices[name]) ? <ObjectFields path={ipath} schema={choices[name]} value={isObj(v) ? v : {}} hide={[TYPE_PROPERTY]}
                  onChange={(nv) => onChange(value.map((x, j) => (j === i ? { ...nv, [TYPE_PROPERTY]: name } : x)))} ctx={ctx} /> : <Errors ctx={ctx} path={`${ipath}.${TYPE_PROPERTY}`} />)
                  : <ObjectFields path={ipath} schema={items} value={isObj(v) ? v : {}} onChange={(nv) => onChange(value.map((x, j) => (j === i ? nv : x)))} ctx={ctx} />}
              </CollapsibleItem>
            ) : (
              <Widget id={"f" + ipath.replace(/[^a-zA-Z0-9]/g, "_")} prop={items} value={v} required ctx={ctx}
                onChange={(nv) => onChange(value.map((x, j) => (j === i ? (nv === undefined ? blankFor(items) : nv) : x)))} />
            )}
            <Errors ctx={ctx} path={ipath} />
          </div>
        );
      })}
      {!ro && (
        <div className="flist-add">
          {choices ? Object.keys(choices).map((c) => (
            <button key={c} type="button" className="btn ghost sm" disabled={full} onClick={() => onChange([...value, blankFor(items, c)])}>Add {c}</button>
          )) : <button type="button" className="btn ghost sm" disabled={full} onClick={() => onChange([...value, blankFor(items)])}>Add</button>}
          {max !== undefined && <span className="meta">{value.length} of {max}</span>}
        </div>
      )}
    </div>
  );
}

function CollapsibleItem({ open, children }: { open: boolean; children: ReactNode }) {
  const [shown, setShown] = useState(open);
  useEffect(() => { if (open) setShown(true); }, [open]);
  return shown
    ? <div className="flist-body"><div className="fgrid">{children}</div><button type="button" className="linkish small" onClick={() => setShown(false)}>Collapse</button></div>
    : <button type="button" className="linkish small" onClick={() => setShown(true)}>Edit</button>;
}
