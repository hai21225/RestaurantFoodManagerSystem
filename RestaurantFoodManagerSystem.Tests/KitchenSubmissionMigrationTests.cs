using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using RestaurantFoodManagerSystem.Infrastructure.Persistence;
using RestaurantFoodManagerSystem.Migrations;
using Xunit;

namespace RestaurantFoodManagerSystem.Tests;

public sealed class KitchenSubmissionMigrationTests
{
    [Fact]
    public async Task MigrationPreservesLegacyTickets_AndEnforcesNullableGroupsAndSenderForeignKey()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options);
        // Database thử ở schema cũ: đã có người dùng, đơn và phiếu bếp; không sửa DB vận hành.
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE users (Id INTEGER PRIMARY KEY);
            CREATE TABLE orders (OrderId INTEGER PRIMARY KEY);
            INSERT INTO users (Id) VALUES (7);
            INSERT INTO orders (OrderId) VALUES (16);
            CREATE TABLE kitchen_orders (
                KitchenOrderId INTEGER PRIMARY KEY, OrderId INTEGER NOT NULL,
                Status TEXT NOT NULL, SentAt TEXT NOT NULL, StartedAt TEXT NULL,
                CompletedAt TEXT NULL, Priority INTEGER NOT NULL,
                FOREIGN KEY (OrderId) REFERENCES orders (OrderId) ON DELETE CASCADE);
            INSERT INTO kitchen_orders (KitchenOrderId, OrderId, Status, SentAt, Priority)
                VALUES (23, 16, 'Completed', '2026-11-12 05:00:00', 2);
            """);
        var migration = new AddKitchenSubmissionTracking();
        var commands = db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations, db.GetService<IDesignTimeModel>().Model);
        foreach (var command in commands) await db.Database.ExecuteSqlRawAsync(command.CommandText);

        var legacy = await db.KitchenOrders.AsNoTracking().SingleAsync();
        Assert.Equal(23, legacy.KitchenOrderId);
        Assert.Equal("Completed", legacy.Status);
        Assert.Equal(2, legacy.Priority);
        Assert.Null(legacy.SubmittedByUserId);
        Assert.Null(legacy.SubmittedByType);
        Assert.Null(legacy.SubmissionKind);

        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO kitchen_orders (KitchenOrderId, OrderId, Status, SentAt, Priority, SubmittedByUserId, SubmittedByType, SubmissionKind)
                VALUES (24, 16, 'Pending', '2026-12-04 06:00:00', 0, 7, 'Staff', 'OrderSubmission');
            """);
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE kitchen_orders SET SubmittedByType = 'Admin' WHERE KitchenOrderId = 24"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE kitchen_orders SET SubmissionKind = 'Anything' WHERE KitchenOrderId = 24"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("UPDATE kitchen_orders SET SubmittedByUserId = 999 WHERE KitchenOrderId = 24"));
        await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM users WHERE Id = 7"));
    }
}
