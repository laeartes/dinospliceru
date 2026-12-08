using System;

using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace DinoSplicer.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddVideoSessionAndExpiration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "expires_at",
                table: "videos",
                type: "timestamp with time zone",
                nullable: false,
                defaultValueSql: "now() + interval '48 hours'");

            migrationBuilder.AddColumn<Guid>(
                name: "session_id",
                table: "videos",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateIndex(
                name: "ix_videos_session_id_expires_at",
                table: "videos",
                columns: new[] { "session_id", "expires_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_videos_session_id_expires_at",
                table: "videos");

            migrationBuilder.DropColumn(
                name: "expires_at",
                table: "videos");

            migrationBuilder.DropColumn(
                name: "session_id",
                table: "videos");
        }
    }
}
