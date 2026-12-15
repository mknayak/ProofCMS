-- Content packages installed on a site (schemas, a theme layer and prompt templates shipped together). One row per site and
-- package; an upgrade updates the row, and the audit log keeps the history.
CREATE TABLE site_package (
    id            text PRIMARY KEY,
    site_id       text NOT NULL REFERENCES site(id),
    name          text NOT NULL,
    version       text NOT NULL,
    status        text NOT NULL,
    source        text NOT NULL,
    files         jsonb NOT NULL DEFAULT '{}',
    schemas       text[] NOT NULL DEFAULT '{}',
    prompts       text[] NOT NULL DEFAULT '{}',
    theme         text NULL,
    installed_by  text NOT NULL,
    installed_at  timestamptz NOT NULL,
    updated_at    timestamptz NOT NULL
);
CREATE UNIQUE INDEX ux_site_package_name ON site_package (site_id, name);
