-- Auditor role: read-only per site (proof records, the audit log). Memberships can end at a set time, e.g. an outside auditor.
ALTER TABLE group_member ADD COLUMN until timestamptz;
-- Every existing site gets an empty Auditors group, as new sites do.
INSERT INTO user_group (id, site_id, name, roles)
SELECT 'grp_' || replace(gen_random_uuid()::text, '-', ''), s.id, s.name || ' Auditors', ARRAY['auditor']
FROM site s
WHERE NOT EXISTS (SELECT 1 FROM user_group g WHERE g.site_id = s.id AND 'auditor' = ANY (g.roles))
  AND NOT EXISTS (SELECT 1 FROM user_group g WHERE g.site_id = s.id AND g.name = s.name || ' Auditors');
