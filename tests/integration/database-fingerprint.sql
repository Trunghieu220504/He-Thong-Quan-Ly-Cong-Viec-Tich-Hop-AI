SELECT format(
  'SELECT %L || '':'' || count(*) || '':'' || coalesce(md5(string_agg(row_to_json(t)::text, '','' ORDER BY row_to_json(t)::text)), '''') FROM %I.%I t;',
  schemaname || '.' || tablename, schemaname, tablename)
FROM pg_tables
WHERE schemaname !~ '^pg_' AND schemaname <> 'information_schema'
ORDER BY schemaname, tablename
\gexec
