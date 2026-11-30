using Microsoft.EntityFrameworkCore;

namespace RestaurantFoodManagerSystem.Infrastructure.Persistence;

public partial class AppDbContext
{
    public DbSet<AiGuestSession> AiGuestSessions { get; set; }
    public DbSet<AiConversation> AiConversations { get; set; }
    public DbSet<AiConversationMessage> AiConversationMessages { get; set; }

    private static void ConfigureAiConversations(ModelBuilder modelBuilder, bool isSqlServer)
    {
        modelBuilder.Entity<AiGuestSession>(e =>
        {
            e.ToTable("ai_guest_sessions");
            e.HasKey(x => x.Id);
            e.Property(x => x.TokenHash).IsRequired().HasMaxLength(64).IsUnicode(false);
            e.HasIndex(x => x.TokenHash).IsUnique();
        });
        modelBuilder.Entity<AiConversation>(e =>
        {
            e.ToTable("ai_conversations", table =>
            {
                table.HasCheckConstraint("CK_AiConversation_Owner", "([OwnerUserId] IS NOT NULL AND [GuestSessionId] IS NULL) OR ([OwnerUserId] IS NULL AND [GuestSessionId] IS NOT NULL)");
                table.HasCheckConstraint("CK_AiConversation_Type", "[Type] IN ('MenuConsult', 'AdminAnalytics') AND ([Type] <> 'AdminAnalytics' OR [OwnerUserId] IS NOT NULL)");
                table.HasCheckConstraint("CK_AiConversation_Processing", "([ActiveRequestId] IS NULL AND [ProcessingExpiresAtUtc] IS NULL) OR ([ActiveRequestId] IS NOT NULL AND [ProcessingExpiresAtUtc] IS NOT NULL)");
                table.HasCheckConstraint("CK_AiConversation_Turn", "[NextTurnNumber] > 0");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Type).HasMaxLength(20).IsUnicode(false).IsRequired();
            e.Property(x => x.RowVersion).IsRowVersion();
            if (!isSqlServer) e.Property(x => x.RowVersion).HasDefaultValue(Array.Empty<byte>()).ValueGeneratedNever();
            e.HasOne<Users>().WithMany().HasForeignKey(x => x.OwnerUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AiGuestSession>().WithMany().HasForeignKey(x => x.GuestSessionId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.OwnerUserId, x.UpdatedAtUtc });
            e.HasIndex(x => new { x.GuestSessionId, x.UpdatedAtUtc });
        });
        modelBuilder.Entity<AiConversationMessage>(e =>
        {
            e.ToTable("ai_conversation_messages", table =>
            {
                table.HasCheckConstraint("CK_AiMessage_Role", "[MessageRole] IN ('user', 'assistant')");
                table.HasCheckConstraint("CK_AiMessage_Status", "[Status] IN ('Processing', 'Completed', 'Failed')");
                table.HasCheckConstraint("CK_AiMessage_Turn", "[TurnNumber] > 0");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.MessageRole).IsRequired().HasMaxLength(10).IsUnicode(false);
            e.Property(x => x.Status).IsRequired().HasMaxLength(12).IsUnicode(false);
            e.Property(x => x.Content).IsRequired();
            e.Property(x => x.RequestHash).HasMaxLength(64).IsUnicode(false);
            e.HasOne<AiConversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Users>().WithMany().HasForeignKey(x => x.SenderUserId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ConversationId, x.TurnNumber, x.MessageRole }).IsUnique();
            e.HasIndex(x => new { x.ConversationId, x.ClientRequestId }).IsUnique()
                .HasFilter(isSqlServer ? "[ClientRequestId] IS NOT NULL" : "\"ClientRequestId\" IS NOT NULL");
        });
    }
}
