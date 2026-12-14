-- Answers visitors send through published forms (the Form component). item_id is the item holding the form:
-- a shared Form item, or the page whose inline block block_id is the form.
CREATE TABLE form_submission (
    id          text PRIMARY KEY,
    site_id     text NOT NULL REFERENCES site(id),
    item_id     text NOT NULL,
    block_id    text NULL,
    version_id  text NOT NULL,
    page_url    text NULL,
    answers     jsonb NOT NULL DEFAULT '{}',
    created_at  timestamptz NOT NULL
);
CREATE INDEX ix_form_submission_site ON form_submission (site_id, created_at DESC);
CREATE INDEX ix_form_submission_form ON form_submission (site_id, item_id, block_id, created_at DESC);
