using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BoxieHub.Migrations
{
    /// <inheritdoc />
    public partial class CompleteOwnerCascadesBeforeReferenceChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Albums_Albums_ParentId",
                table: "Albums");

            migrationBuilder.DropForeignKey(
                name: "FK_AlbumTracks_MediaLibraryItems_MediaLibraryItemId",
                table: "AlbumTracks");

            migrationBuilder.DropForeignKey(
                name: "FK_AlbumUploads_Albums_AlbumId",
                table: "AlbumUploads");

            migrationBuilder.DropForeignKey(
                name: "FK_AlbumUploads_FamilyProfiles_FamilyProfileId",
                table: "AlbumUploads");

            migrationBuilder.AddForeignKey(
                name: "FK_Albums_Albums_ParentId",
                table: "Albums",
                column: "ParentId",
                principalTable: "Albums",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_AlbumTracks_MediaLibraryItems_MediaLibraryItemId",
                table: "AlbumTracks",
                column: "MediaLibraryItemId",
                principalTable: "MediaLibraryItems",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_AlbumUploads_Albums_AlbumId",
                table: "AlbumUploads",
                column: "AlbumId",
                principalTable: "Albums",
                principalColumn: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_AlbumUploads_FamilyProfiles_FamilyProfileId",
                table: "AlbumUploads",
                column: "FamilyProfileId",
                principalTable: "FamilyProfiles",
                principalColumn: "Id");

            // Owner deletion cascades through existing library tables and the
            // newer family tables. Check references after all cascades commit,
            // regardless of PostgreSQL's trigger creation order.
            migrationBuilder.Sql("""
                ALTER TABLE "Albums" ALTER CONSTRAINT "FK_Albums_Albums_ParentId" DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE "AlbumTracks" ALTER CONSTRAINT "FK_AlbumTracks_MediaLibraryItems_MediaLibraryItemId" DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE "AlbumUploads" ALTER CONSTRAINT "FK_AlbumUploads_Albums_AlbumId" DEFERRABLE INITIALLY DEFERRED;
                ALTER TABLE "AlbumUploads" ALTER CONSTRAINT "FK_AlbumUploads_FamilyProfiles_FamilyProfileId" DEFERRABLE INITIALLY DEFERRED;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Albums_Albums_ParentId",
                table: "Albums");

            migrationBuilder.DropForeignKey(
                name: "FK_AlbumTracks_MediaLibraryItems_MediaLibraryItemId",
                table: "AlbumTracks");

            migrationBuilder.DropForeignKey(
                name: "FK_AlbumUploads_Albums_AlbumId",
                table: "AlbumUploads");

            migrationBuilder.DropForeignKey(
                name: "FK_AlbumUploads_FamilyProfiles_FamilyProfileId",
                table: "AlbumUploads");

            migrationBuilder.AddForeignKey(
                name: "FK_Albums_Albums_ParentId",
                table: "Albums",
                column: "ParentId",
                principalTable: "Albums",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_AlbumTracks_MediaLibraryItems_MediaLibraryItemId",
                table: "AlbumTracks",
                column: "MediaLibraryItemId",
                principalTable: "MediaLibraryItems",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_AlbumUploads_Albums_AlbumId",
                table: "AlbumUploads",
                column: "AlbumId",
                principalTable: "Albums",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_AlbumUploads_FamilyProfiles_FamilyProfileId",
                table: "AlbumUploads",
                column: "FamilyProfileId",
                principalTable: "FamilyProfiles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
