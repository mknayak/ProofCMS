-- Proof report, step 2: a signed, chained proof record for every version that goes live, and events about it.
CREATE TABLE proof_key (
    id                    text PRIMARY KEY,
    public_key            text NOT NULL,
    private_key_protected text NOT NULL,
    created_at            timestamptz NOT NULL,
    retired_at            timestamptz
);
CREATE UNIQUE INDEX ux_proof_key_active ON proof_key ((true)) WHERE retired_at IS NULL;

CREATE TABLE proof_record (
    id              text PRIMARY KEY,
    site_id         text NOT NULL REFERENCES site(id),
    seq             bigint NOT NULL,
    kind            text NOT NULL,
    item_id         text,
    version_id      text,
    about_record_id text REFERENCES proof_record(id),
    approval        text,
    title           text NOT NULL DEFAULT '',
    body            text NOT NULL,
    hash            text NOT NULL,
    prev_hash       text,
    key_id          text NOT NULL REFERENCES proof_key(id),
    signature       text NOT NULL,
    rebuilt         boolean NOT NULL DEFAULT false,
    created_at      timestamptz NOT NULL,
    UNIQUE (site_id, seq)
);
CREATE INDEX ix_proof_record_version ON proof_record (version_id, seq DESC);
CREATE INDEX ix_proof_record_item ON proof_record (item_id, seq DESC);
CREATE INDEX ix_proof_record_site_time ON proof_record (site_id, created_at DESC);

-- Records are never changed or removed, by the application or by hand: a direct change would also break the chain.
CREATE FUNCTION proof_record_is_append_only() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    RAISE EXCEPTION 'proof records cannot be changed or deleted';
END $$;
CREATE TRIGGER proof_record_no_update BEFORE UPDATE OR DELETE ON proof_record FOR EACH ROW EXECUTE FUNCTION proof_record_is_append_only();
CREATE TRIGGER proof_record_no_truncate BEFORE TRUNCATE ON proof_record FOR EACH STATEMENT EXECUTE FUNCTION proof_record_is_append_only();
-- A key may be retired, but its public half never changes.
CREATE FUNCTION proof_key_is_fixed() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'DELETE' OR NEW.public_key IS DISTINCT FROM OLD.public_key OR NEW.id IS DISTINCT FROM OLD.id THEN
        RAISE EXCEPTION 'proof keys cannot be changed or deleted, only retired';
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER proof_key_fixed BEFORE UPDATE OR DELETE ON proof_key FOR EACH ROW EXECUTE FUNCTION proof_key_is_fixed();
