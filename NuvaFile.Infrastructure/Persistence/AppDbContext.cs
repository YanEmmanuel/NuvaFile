using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NuvaFile.Domain.Entities;

namespace NuvaFile.Infrastructure.Persistence;

public class AppDbContext : DbContext
{
    public DbSet<DigitalAsset> Assets => Set<DigitalAsset>();
    public DbSet<AssetChunk> AssetChunks => Set<AssetChunk>();

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        optionsBuilder.UseSqlite($"Data Source={DatabasePathResolver.GetDatabasePath()}");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DigitalAsset>(entity =>
        {
            entity.HasKey(asset => asset.Id);
            entity.HasIndex(asset => asset.FilePath).IsUnique();
            entity.Property(asset => asset.Kind).HasConversion<int>().IsRequired();
            entity.Property(asset => asset.FileName).IsRequired();
            entity.Property(asset => asset.FilePath).IsRequired();
            entity.Property(asset => asset.ParentPath).IsRequired();
            entity.Property(asset => asset.DirectoryDepth).IsRequired();
            entity.Property(asset => asset.Extension).IsRequired();
            entity.Property(asset => asset.ContentHash).IsRequired();
            entity.Property(asset => asset.Preview).IsRequired();
            entity.Property(asset => asset.ExtractionKind).IsRequired();
            entity.HasIndex(asset => asset.Kind);
            entity.HasIndex(asset => asset.ParentPath);
            entity.HasIndex(asset => asset.LastWriteUtc);
            entity.HasMany(asset => asset.Chunks)
                .WithOne(chunk => chunk.Asset)
                .HasForeignKey(chunk => chunk.AssetId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AssetChunk>(entity =>
        {
            entity.HasKey(chunk => chunk.Id);
            entity.HasIndex(chunk => new { chunk.AssetId, chunk.ChunkIndex });
            entity.Property(chunk => chunk.Content).IsRequired();
            entity.Property(chunk => chunk.Embedding)
                .HasConversion(FloatArrayToBytesConverter())
                .HasColumnType("BLOB");
        });
    }

    private static ValueConverter<float[], byte[]> FloatArrayToBytesConverter()
    {
        return new ValueConverter<float[], byte[]>(
            embedding => FloatArrayToBytes(embedding),
            bytes => BytesToFloatArray(bytes));
    }

    private static byte[] FloatArrayToBytes(float[] vector)
    {
        if (vector.Length == 0)
        {
            return [];
        }

        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static float[] BytesToFloatArray(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return [];
        }

        var vector = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, vector, 0, bytes.Length);
        return vector;
    }
}
