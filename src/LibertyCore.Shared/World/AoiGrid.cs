using LibertyCore.World.Configuration;
using Microsoft.Extensions.Options;

namespace LibertyCore.World.Spatial;

/// <summary>
/// Tick-owned 2D Area of Interest (AoI) spatial hash grid for Phase 5 entity visibility.
/// </summary>
public sealed class AoiGrid(IOptions<WorldOptions> options)
{
    private readonly float _cellSize = options.Value.AoiCellSize > 0f ? options.Value.AoiCellSize : 50f;
    private readonly Dictionary<Guid, (int CellX, int CellY)> _entityCells = new();
    private readonly Dictionary<(int CellX, int CellY), HashSet<Guid>> _cells = new();

    public void UpdateEntity(Guid entityId, float x, float y)
    {
        var newCell = ToCell(x, y);

        if (_entityCells.TryGetValue(entityId, out var oldCell))
        {
            if (oldCell == newCell)
            {
                return;
            }

            RemoveFromCell(entityId, oldCell);
        }

        _entityCells[entityId] = newCell;
        if (!_cells.TryGetValue(newCell, out var bucket))
        {
            bucket = new HashSet<Guid>();
            _cells[newCell] = bucket;
        }

        bucket.Add(entityId);
    }

    public void RemoveEntity(Guid entityId)
    {
        if (_entityCells.Remove(entityId, out var oldCell))
        {
            RemoveFromCell(entityId, oldCell);
        }
    }

    public IReadOnlyList<Guid> GetNearbyEntities(float x, float y, int cellRadius = 1)
    {
        var (centerX, centerY) = ToCell(x, y);
        var nearby = new List<Guid>();

        for (int dx = -cellRadius; dx <= cellRadius; dx++)
        {
            for (int dy = -cellRadius; dy <= cellRadius; dy++)
            {
                if (_cells.TryGetValue((centerX + dx, centerY + dy), out var bucket))
                {
                    nearby.AddRange(bucket);
                }
            }
        }

        return nearby;
    }

    private (int CellX, int CellY) ToCell(float x, float y) =>
        ((int)MathF.Floor(x / _cellSize), (int)MathF.Floor(y / _cellSize));

    private void RemoveFromCell(Guid entityId, (int CellX, int CellY) cell)
    {
        if (!_cells.TryGetValue(cell, out var bucket))
        {
            return;
        }

        bucket.Remove(entityId);
        if (bucket.Count == 0)
        {
            _cells.Remove(cell);
        }
    }
}
