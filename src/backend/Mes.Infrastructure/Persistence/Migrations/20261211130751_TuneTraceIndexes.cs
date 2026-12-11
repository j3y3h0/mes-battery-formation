using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Mes.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TuneTraceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CellTraceSummary_RecipeCode_RecipeVersion_FormationStartedAt",
                table: "CellTraceSummary");

            migrationBuilder.CreateIndex(
                name: "IX_CellTraceSummary_RecipeCode_RecipeVersion_FormationStartedAt",
                table: "CellTraceSummary",
                columns: new[] { "RecipeCode", "RecipeVersion", "FormationStartedAt" })
                .Annotation("SqlServer:Include", new[] { "FormationEquipmentId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_CellTraceSummary_RecipeCode_RecipeVersion_FormationStartedAt",
                table: "CellTraceSummary");

            migrationBuilder.CreateIndex(
                name: "IX_CellTraceSummary_RecipeCode_RecipeVersion_FormationStartedAt",
                table: "CellTraceSummary",
                columns: new[] { "RecipeCode", "RecipeVersion", "FormationStartedAt" });
        }
    }
}
