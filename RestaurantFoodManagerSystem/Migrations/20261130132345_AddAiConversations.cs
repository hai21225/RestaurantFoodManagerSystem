using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RestaurantFoodManagerSystem.Migrations
{
    /// <inheritdoc />
    public partial class AddAiConversations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_guest_sessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TokenHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_guest_sessions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ai_conversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Type = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    OwnerUserId = table.Column<int>(type: "int", nullable: true),
                    GuestSessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ContextStateJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    NextTurnNumber = table.Column<long>(type: "bigint", nullable: false),
                    ActiveRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProcessingExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_conversations", x => x.Id);
                    table.CheckConstraint("CK_AiConversation_Owner", "([OwnerUserId] IS NOT NULL AND [GuestSessionId] IS NULL) OR ([OwnerUserId] IS NULL AND [GuestSessionId] IS NOT NULL)");
                    table.CheckConstraint("CK_AiConversation_Processing", "([ActiveRequestId] IS NULL AND [ProcessingExpiresAtUtc] IS NULL) OR ([ActiveRequestId] IS NOT NULL AND [ProcessingExpiresAtUtc] IS NOT NULL)");
                    table.CheckConstraint("CK_AiConversation_Turn", "[NextTurnNumber] > 0");
                    table.CheckConstraint("CK_AiConversation_Type", "[Type] IN ('MenuConsult', 'AdminAnalytics') AND ([Type] <> 'AdminAnalytics' OR [OwnerUserId] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_ai_conversations_ai_guest_sessions_GuestSessionId",
                        column: x => x.GuestSessionId,
                        principalTable: "ai_guest_sessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ai_conversations_users_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ai_conversation_messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ConversationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TurnNumber = table.Column<long>(type: "bigint", nullable: false),
                    MessageRole = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    SenderUserId = table.Column<int>(type: "int", nullable: true),
                    ClientRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RequestHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "varchar(12)", unicode: false, maxLength: 12, nullable: false),
                    ResponsePayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CompletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ai_conversation_messages", x => x.Id);
                    table.CheckConstraint("CK_AiMessage_Role", "[MessageRole] IN ('user', 'assistant')");
                    table.CheckConstraint("CK_AiMessage_Status", "[Status] IN ('Processing', 'Completed', 'Failed')");
                    table.CheckConstraint("CK_AiMessage_Turn", "[TurnNumber] > 0");
                    table.ForeignKey(
                        name: "FK_ai_conversation_messages_ai_conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "ai_conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ai_conversation_messages_users_SenderUserId",
                        column: x => x.SenderUserId,
                        principalTable: "users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ai_conversation_messages_ConversationId_ClientRequestId",
                table: "ai_conversation_messages",
                columns: new[] { "ConversationId", "ClientRequestId" },
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ai_conversation_messages_ConversationId_TurnNumber_MessageRole",
                table: "ai_conversation_messages",
                columns: new[] { "ConversationId", "TurnNumber", "MessageRole" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ai_conversation_messages_SenderUserId",
                table: "ai_conversation_messages",
                column: "SenderUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ai_conversations_GuestSessionId_UpdatedAtUtc",
                table: "ai_conversations",
                columns: new[] { "GuestSessionId", "UpdatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_conversations_OwnerUserId_UpdatedAtUtc",
                table: "ai_conversations",
                columns: new[] { "OwnerUserId", "UpdatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ai_guest_sessions_TokenHash",
                table: "ai_guest_sessions",
                column: "TokenHash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_conversation_messages");

            migrationBuilder.DropTable(
                name: "ai_conversations");

            migrationBuilder.DropTable(
                name: "ai_guest_sessions");
        }
    }
}
