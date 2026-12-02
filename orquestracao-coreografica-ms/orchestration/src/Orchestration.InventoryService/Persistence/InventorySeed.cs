using Microsoft.EntityFrameworkCore;
using Orchestration.InventoryService.Domain;

namespace Orchestration.InventoryService.Persistence;

/// <summary>Catálogo inicial da demonstração (inclui um SKU sem estoque para o cenário de falha).</summary>
public static class InventorySeed
{
    public static async Task SeedAsync(InventoryDbContext db)
    {
        if (await db.Products.AnyAsync()) return;
        db.Products.AddRange(
            new Product("PS5", "PlayStation 5", available: 10),
            new Product("XBOX-SX", "Xbox Series X", available: 5),
            new Product("SWITCH-2", "Nintendo Switch 2", available: 0));
        await db.SaveChangesAsync();
    }
}
