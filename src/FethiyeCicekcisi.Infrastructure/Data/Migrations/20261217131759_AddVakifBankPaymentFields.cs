using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FethiyeCicekcisi.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVakifBankPaymentFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                table: "Payments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "EnrollmentRequestId",
                table: "Payments",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReturnTokenExpiresAt",
                table: "Payments",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReturnTokenHash",
                table: "Payments",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payments_ReturnTokenHash",
                table: "Payments",
                column: "ReturnTokenHash");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Payments_ReturnTokenHash",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "EnrollmentRequestId",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ReturnTokenExpiresAt",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ReturnTokenHash",
                table: "Payments");
        }
    }
}
