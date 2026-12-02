namespace Orchestration.InventoryService.Domain;

/// <summary>Produto em estoque. Reservar, repor e liberar unidades são operações do próprio agregado.</summary>
public sealed class Product
{
    private Product() { } // EF Core

    public Product(string sku, string name, int available)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sku);
        ArgumentOutOfRangeException.ThrowIfNegative(available);
        Sku = sku;
        Name = name;
        Available = available;
    }

    public string Sku { get; private set; } = "";
    public string Name { get; private set; } = "";
    public int Available { get; private set; }
    public int Reserved { get; private set; }
    public int Version { get; private set; }

    public bool CanReserve(int quantity) => quantity > 0 && Available >= quantity;

    public void Reserve(int quantity)
    {
        if (!CanReserve(quantity))
            throw new InvalidOperationException($"Estoque insuficiente de {Sku}: solicitado {quantity}, disponível {Available}");
        Available -= quantity;
        Reserved += quantity;
        Version++;
    }

    public void Release(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (quantity > Reserved)
            throw new InvalidOperationException($"Não é possível liberar {quantity}x {Sku}: apenas {Reserved} reservado(s)");
        Available += quantity;
        Reserved -= quantity;
        Version++;
    }

    /// <summary>Entrada de mercadoria.</summary>
    public void Restock(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        Available += quantity;
        Version++;
    }
}
