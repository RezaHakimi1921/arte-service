using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

/// <summary>Anonymous landing-site funnel events (doc 58 §6). No IP/mobile/form text.</summary>
[DbContext(typeof(ArteDbContext))]
[Migration("20261218094500_SiteEvents")]
public class SiteEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE SCHEMA IF NOT EXISTS usage;

            CREATE TABLE IF NOT EXISTS usage.site_events (
              id uuid NOT NULL DEFAULT gen_random_uuid(),
              occurred_at timestamptz NOT NULL DEFAULT now(),
              name text NOT NULL,
              visitor_id uuid NOT NULL,
              utm_source text,
              utm_medium text,
              utm_campaign text,
              referrer_host text,
              device text,
              placement text,
              PRIMARY KEY (id, occurred_at)
            ) PARTITION BY RANGE (occurred_at);

            CREATE TABLE IF NOT EXISTS usage.site_events_default PARTITION OF usage.site_events DEFAULT;

            CREATE INDEX IF NOT EXISTS site_events_occurred_brin ON usage.site_events USING brin (occurred_at);
            CREATE INDEX IF NOT EXISTS site_events_name_occurred ON usage.site_events (name, occurred_at);

            CREATE OR REPLACE FUNCTION usage.ensure_site_month_partition(month_start date)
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
              part_name := 'site_events_' || to_char(month_start, 'YYYY_MM');
              IF to_regclass('usage.' || part_name) IS NOT NULL THEN
                RETURN;
              END IF;
              BEGIN
                EXECUTE format(
                  'CREATE TABLE usage.%I PARTITION OF usage.site_events FOR VALUES FROM (%L) TO (%L)',
                  part_name,
                  to_char(from_ts AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS') || '+00',
                  to_char(to_ts AT TIME ZONE 'UTC', 'YYYY-MM-DD HH24:MI:SS') || '+00');
              EXCEPTION WHEN duplicate_table THEN
                NULL;
              END;
            END;
            $fn$;

            SELECT usage.ensure_site_month_partition((date_trunc('month', now() AT TIME ZONE 'UTC'))::date);
            SELECT usage.ensure_site_month_partition((date_trunc('month', now() AT TIME ZONE 'UTC') + INTERVAL '1 month')::date);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP FUNCTION IF EXISTS usage.ensure_site_month_partition(date);
            DROP TABLE IF EXISTS usage.site_events;
            """);
    }
}
