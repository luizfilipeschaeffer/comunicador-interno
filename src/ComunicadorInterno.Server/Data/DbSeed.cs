using ComunicadorInterno.Shared;
using Microsoft.EntityFrameworkCore;

namespace ComunicadorInterno.Server.Data;

public static class DbSeed
{
    public static async Task InitializeAsync(AppDbContext db)
    {
        await db.Database.EnsureCreatedAsync();

        if (!await db.Sectors.AnyAsync(s => s.IsAdmin))
        {
            db.Sectors.Add(new Sector
            {
                Name = AppConstants.AdminSectorName,
                NormalizedName = AppConstants.AdminSectorName.ToUpperInvariant(),
                IsAdmin = true,
                Order = 0
            });
        }

        var order = 10;
        foreach (var name in AppConstants.ClientSectors)
        {
            var normalized = name.ToUpperInvariant();
            if (!await db.Sectors.AnyAsync(s => s.NormalizedName == normalized))
            {
                db.Sectors.Add(new Sector
                {
                    Name = name,
                    NormalizedName = normalized,
                    IsAdmin = false,
                    Order = order
                });
            }

            order += 10;
        }

        if (!await db.MessageTemplates.AnyAsync())
        {
            db.MessageTemplates.AddRange(
                new MessageTemplate
                {
                    Title = "Comparecer agora",
                    Body = "Por favor, compareça imediatamente à sala da diretoria."
                },
                new MessageTemplate
                {
                    Title = "Ligação urgente",
                    Body = "Há uma ligação urgente para você. Atenda ou retorne o mais rápido possível."
                },
                new MessageTemplate
                {
                    Title = "Reunião",
                    Body = "Você foi chamado(a) para uma reunião. Dirija-se à sala indicada."
                });
        }

        await db.SaveChangesAsync();
    }
}
