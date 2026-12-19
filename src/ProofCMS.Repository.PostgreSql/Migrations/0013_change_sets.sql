-- Change sets: one change in many items, approved, sent back or withdrawn together, published in one job.
CREATE TABLE change_set (
    id text PRIMARY KEY,
    site_id text NOT NULL REFERENCES site(id),
    title text NOT NULL,
    find text NOT NULL,
    replace text NOT NULL,
    note text,
    status text NOT NULL,
    item_ids text[] NOT NULL DEFAULT '{}',
    version_ids text[] NOT NULL DEFAULT '{}',
    changes jsonb NOT NULL DEFAULT '[]',
    left_out jsonb NOT NULL DEFAULT '[]',
    created_by text NOT NULL,
    agent text,
    created_at timestamptz NOT NULL,
    decided_by text,
    decided_at timestamptz,
    decision_note text,
    publish_job_id text
);
CREATE INDEX change_set_site ON change_set (site_id, created_at DESC);
CREATE INDEX change_set_versions ON change_set USING gin (version_ids);
