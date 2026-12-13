using Arte.Core.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Arte.Core.Data.Migrations;

/// <summary>
/// Small warehouse (doc 55). Recomputed by the nightly job; not mapped in EF.
/// fact_business_daily uses the same intake, delivery, receipts and survey cohort as report V2.
/// </summary>
[DbContext(typeof(ArteDbContext))]
[Migration("20261213140100_AnalyticsWarehouse")]
public class AnalyticsWarehouse : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE SCHEMA IF NOT EXISTS analytics;

            CREATE TABLE analytics.dim_date (
              date_key date PRIMARY KEY,
              gregorian_year int NOT NULL,
              gregorian_month int NOT NULL,
              gregorian_day int NOT NULL,
              jalali_year int NOT NULL,
              jalali_month int NOT NULL,
              jalali_day int NOT NULL,
              weekday int NOT NULL,
              is_holiday boolean NOT NULL
            );

            CREATE TABLE analytics.dim_tenant (
              tenant_id uuid PRIMARY KEY,
              business_type text,
              joined_at timestamptz,
              name text
            );

            CREATE TABLE analytics.dim_member (
              membership_id uuid PRIMARY KEY,
              tenant_id uuid NOT NULL,
              user_id uuid NOT NULL,
              role text NOT NULL
            );

            CREATE TABLE analytics.fact_usage_daily (
              date_key date NOT NULL,
              tenant_id uuid NOT NULL,
              role text NOT NULL,
              event_name text NOT NULL,
              screen text NOT NULL DEFAULT '',
              event_count int NOT NULL,
              user_count int NOT NULL,
              session_count int NOT NULL,
              duration_avg_ms int,
              duration_p95_ms int,
              error_count int NOT NULL,
              PRIMARY KEY (date_key, tenant_id, role, event_name, screen)
            );

            CREATE TABLE analytics.fact_flow_session (
              session_id uuid NOT NULL,
              flow text NOT NULL,
              tenant_id uuid NOT NULL,
              user_id uuid NOT NULL,
              role text NOT NULL,
              started_at timestamptz NOT NULL,
              ended_at timestamptz,
              duration_ms int,
              last_step text,
              status text NOT NULL,
              PRIMARY KEY (session_id, flow),
              CONSTRAINT fact_flow_session_status CHECK (status IN ('done', 'abandoned', 'open'))
            );

            CREATE TABLE analytics.fact_business_daily (
              date_key date NOT NULL,
              tenant_id uuid NOT NULL,
              intake_count int NOT NULL,
              delivery_count int NOT NULL,
              received_rials bigint NOT NULL,
              survey_sent int NOT NULL,
              survey_responses int NOT NULL,
              PRIMARY KEY (date_key, tenant_id)
            );

            CREATE TABLE analytics.job_run (
              id bigserial PRIMARY KEY,
              job_name text NOT NULL,
              day date NOT NULL,
              status text NOT NULL,
              row_count int NOT NULL DEFAULT 0,
              error text,
              started_at timestamptz NOT NULL,
              finished_at timestamptz
            );

            CREATE INDEX IF NOT EXISTS job_run_name_day ON analytics.job_run (job_name, day);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP SCHEMA IF EXISTS analytics CASCADE;");
    }
}
