using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PickNBook.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingReviewLinkToTestimonials : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "PassportExpiryDate",
                table: "travelers",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BookingReference",
                table: "testimonials",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "BookingType",
                table: "testimonials",
                type: "varchar(30)",
                maxLength: 30,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<int>(
                name: "UserId",
                table: "testimonials",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_testimonials_BookingType_BookingReference",
                table: "testimonials",
                columns: new[] { "BookingType", "BookingReference" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_testimonials_BookingType_BookingReference",
                table: "testimonials");

            migrationBuilder.DropColumn(
                name: "PassportExpiryDate",
                table: "travelers");

            migrationBuilder.DropColumn(
                name: "BookingReference",
                table: "testimonials");

            migrationBuilder.DropColumn(
                name: "BookingType",
                table: "testimonials");

            migrationBuilder.DropColumn(
                name: "UserId",
                table: "testimonials");
        }
    }
}
