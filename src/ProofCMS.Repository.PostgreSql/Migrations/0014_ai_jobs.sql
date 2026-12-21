-- AI Jobs: one instruction run over many items, planned, approved by a person, run by the Worker, then published or sent as one set.
CREATE TABLE ai_job (
    id text PRIMARY KEY,
    site_id text NOT NULL REFERENCES site(id),
    title text NOT NULL,
    instruction text NOT NULL,
    target text NOT NULL,
    filter jsonb NOT NULL DEFAULT '{}',
    status text NOT NULL,
    item_ids text[] NOT NULL DEFAULT '{}',
    changes jsonb NOT NULL DEFAULT '[]',
    created_by text NOT NULL,
    agent text,
    created_at timestamptz NOT NULL,
    approved_by text,
    approved_at timestamptz,
    started_at timestamptz,
    finished_at timestamptz,
    change_set_id text,
    publish_job_id text,
    tokens bigint NOT NULL DEFAULT 0,
    error text
);
CREATE INDEX ai_job_site ON ai_job (site_id, created_at DESC);
CREATE INDEX ai_job_approved ON ai_job (approved_at) WHERE status = 'approved';
