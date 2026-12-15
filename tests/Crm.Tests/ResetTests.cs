using Crm.Domain;
using Crm.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Crm.Tests;

public sealed class ResetTests
{
    [Fact]
    public async Task Reset_replaces_the_rows_without_dropping_the_database()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new CrmDbContext(new DbContextOptionsBuilder<CrmDbContext>().UseSqlite(connection).Options);
        var today = new DateOnly(2026, 12, 16);
        await Seed.ResetAsync(db, today);
        // A table EF does not know about survives a row reset, and would not survive a drop and recreate.
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE Marker (Id INTEGER)");
        db.Add(new Customer { Id = "C9", Name = "Extra", OwnerId = "sara" });
        await db.SaveChangesAsync();

        await Seed.ResetAsync(db, today);

        Assert.Equal(3, await db.Customers.CountAsync());
        Assert.Equal(3, await db.Users.CountAsync());
        Assert.Equal(3, await db.Emails.CountAsync());
        Assert.Empty(await db.Database.SqlQueryRaw<int>("SELECT Id AS Value FROM Marker").ToListAsync());
    }
}
