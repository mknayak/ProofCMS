-- Import batches: one import of an import package (docs/import-package) and its report, which submit and undo work from.
CREATE TABLE import_batch (
    id text PRIMARY KEY,
    site_id text NOT NULL REFERENCES site(id),
    name text NOT NULL,
    source text,
    status text NOT NULL,
    report jsonb NOT NULL DEFAULT '{}',
    created_by text NOT NULL,
    agent text,
    created_at timestamptz NOT NULL,
    updated_at timestamptz NOT NULL
);
CREATE INDEX import_batch_site ON import_batch (site_id, created_at DESC);
