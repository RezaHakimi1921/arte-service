using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

/// <summary>
/// Raw usage log (doc 55). Not an EF entity: partitions are maintained with SQL.
/// Monthly bounds are UTC. Rows that miss a month partition land in usage.events_default.
/// </summary>
[DbContext(typeof(ArteDbContext))]
[Migration("20261213140000_UsageEvents")]
public class UsageEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE SCHEMA IF NOT EXISTS usage;

            CREATE TABLE usage.events (
              event_id uuid NOT NULL,
              occurred_at timestamptz NOT NULL,
              received_at timestamptz NOT NULL DEFAULT now(),
              tenant_id uuid NOT NULL,
              user_id uuid NOT NULL,
              role text NOT NULL,
              session_id uuid NOT NULL,
              name text NOT NULL,
              screen text,
              flow text,
              step text,
              duration_ms int,
              ok boolean,
              app_version text,
              device text,
              props jsonb,
              PRIMARY KEY (event_id, occurred_at)
            ) PARTITION BY RANGE (occurred_at);

            CREATE INDEX IF NOT EXISTS events_tenant_occurred ON usage.events (tenant_id, occurred_at);
            CREATE INDEX IF NOT EXISTS events_occurred_brin ON usage.events USING brin (occurred_at);

            CREATE TABLE usage.events_default PARTITION OF usage.events DEFAULT;

            CREATE OR REPLACE FUNCTION usage.ensure_month_partition(month_start date)
            RETURNS void
            LANGUAGE plpgsql
            AS $fn$
            DECLARE
              part_name text;
              from_ts timestamptz;
              to_ts timestamptz;
            BEGIN
              IF month_start IS NULL OR extract(day FROM month_start) <> 1 THEN
                RAISE EXCEPTION 'month_start must be the first UTC day of a month';
              END IF;
              from_ts := month_start::timestamp AT TIME ZONE 'UTC';
              to_ts := (month_start + INTERVAL '1 month')::timestamp AT TIME ZONE 'UTC';
              part_name := 'events_' || to_char(month_start, 'YYYY_MM');
              IF to_regclass('usage.' || part_name) IS NOT NULL THEN
                RETURN;
              END IF;
              BEGIN
                EXECUTE format(
                  'CREATE TABLE usage.%I PARTITION OF usage.events FOR VALUES FROM (%L) TO (%L)',
                  part_name,
                  to_char(from_ts AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS') || '+00',
                  to_char(to_ts AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS') || '+00');
              EXCEPTION WHEN duplicate_table THEN
                NULL;
              END;
            END;
            $fn$;

            SELECT usage.ensure_month_partition((date_trunc('month', now() AT TIME ZONE 'UTC'))::date);
            SELECT usage.ensure_month_partition((date_trunc('month', now() AT TIME ZONE 'UTC') + INTERVAL '1 month')::date);
            SELECT usage.ensure_month_partition((date_trunc('month', now() AT TIME ZONE 'UTC') + INTERVAL '2 month')::date);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP SCHEMA IF EXISTS usage CASCADE;");
    }
}
