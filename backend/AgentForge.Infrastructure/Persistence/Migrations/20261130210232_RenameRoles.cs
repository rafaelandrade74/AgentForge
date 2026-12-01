using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AgentForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RenameRoles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql("""UPDATE "AgentRuns" SET "Role" = 'Orchestrator' WHERE "Role" = 'ScrumMaster'""");
                migrationBuilder.Sql("""UPDATE "AgentRuns" SET "Role" = 'Reviewer' WHERE "Role" = 'TechLead'""");
                migrationBuilder.Sql("""UPDATE "ReviewFindings" SET "Role" = 'Orchestrator' WHERE "Role" = 'ScrumMaster'""");
                migrationBuilder.Sql("""UPDATE "ReviewFindings" SET "Role" = 'Reviewer' WHERE "Role" = 'TechLead'""");
                migrationBuilder.Sql("""UPDATE "AgentRoleConfigs" SET "Role" = 'Orchestrator' WHERE "Role" = 'ScrumMaster'""");
                migrationBuilder.Sql("""UPDATE "AgentRoleConfigs" SET "Role" = 'Reviewer' WHERE "Role" = 'TechLead'""");
                migrationBuilder.Sql("""UPDATE "ProjectRoleEnvironments" SET "Role" = 'Reviewer' WHERE "Role" = 'TechLead'""");
                migrationBuilder.Sql("""UPDATE "Demands" SET "Roles" = REPLACE("Roles", 'TechLead', 'Reviewer') WHERE "Roles" LIKE '%TechLead%'""");
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            if (migrationBuilder.ActiveProvider == "Npgsql.EntityFrameworkCore.PostgreSQL")
            {
                migrationBuilder.Sql("""UPDATE "AgentRuns" SET "Role" = 'ScrumMaster' WHERE "Role" = 'Orchestrator'""");
                migrationBuilder.Sql("""UPDATE "AgentRuns" SET "Role" = 'TechLead' WHERE "Role" = 'Reviewer'""");
                migrationBuilder.Sql("""UPDATE "ReviewFindings" SET "Role" = 'ScrumMaster' WHERE "Role" = 'Orchestrator'""");
                migrationBuilder.Sql("""UPDATE "ReviewFindings" SET "Role" = 'TechLead' WHERE "Role" = 'Reviewer'""");
                migrationBuilder.Sql("""UPDATE "AgentRoleConfigs" SET "Role" = 'ScrumMaster' WHERE "Role" = 'Orchestrator'""");
                migrationBuilder.Sql("""UPDATE "AgentRoleConfigs" SET "Role" = 'TechLead' WHERE "Role" = 'Reviewer'""");
                migrationBuilder.Sql("""UPDATE "ProjectRoleEnvironments" SET "Role" = 'TechLead' WHERE "Role" = 'Reviewer'""");
            }
        }
    }
}
