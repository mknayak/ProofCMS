-- A site's own themes (Liquid templates, theme.json and assets), one row per uploaded version. Rows are never updated:
-- an upload with changes adds the next version. A site renders with a version only once it is activated in its settings.
CREATE TABLE site_theme (
    id           text PRIMARY KEY,
    site_id      text NOT NULL REFERENCES site(id),
    name         text NOT NULL,
    version      int  NOT NULL,
    description  text NULL,
    extends      text NULL,
    hash         text NOT NULL,
    files        jsonb NOT NULL DEFAULT '{}',
    created_by   text NOT NULL,
    created_at   timestamptz NOT NULL
);
CREATE UNIQUE INDEX ux_site_theme_version ON site_theme (site_id, name, version);
