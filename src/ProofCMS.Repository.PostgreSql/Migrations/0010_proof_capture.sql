-- Proof report, step 1: capture what a proof record needs that wasn't stored.
-- How each person confirmed a workflow action (sign-in method, and the passkey or authenticator check and when).
ALTER TABLE version_event ADD COLUMN auth_method text;
ALTER TABLE version_event ADD COLUMN step_up_at timestamptz;
ALTER TABLE version_event ADD COLUMN step_up_method text;
ALTER TABLE audit_log ADD COLUMN auth_method text;
-- Which check the last step-up used (passkey or totp), so an approval can say how it was confirmed.
ALTER TABLE auth_session ADD COLUMN step_up_method text;
-- The versions a publish job made live, so a live version links to the job (and snapshot) that published it.
ALTER TABLE publish_job ADD COLUMN version_ids text[] NOT NULL DEFAULT '{}';
CREATE INDEX ix_publish_job_versions ON publish_job USING gin (version_ids);
