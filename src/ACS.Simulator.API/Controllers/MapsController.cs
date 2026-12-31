using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Models;
using ACS.Simulator.API.Services;
using Microsoft.AspNetCore.Mvc;

namespace ACS.Simulator.API.Controllers;

[ApiController]
[Route("api/simulator/maps")]
public class MapsController : ControllerBase
{
    private readonly SimulatorService _sim;
    private readonly SimulatorMapGraphLoaderService _mapLoader;
    public MapsController(SimulatorService sim, SimulatorMapGraphLoaderService mapLoader)
    {
        _sim = sim;
        _mapLoader = mapLoader;
    }

    /// <summary>Danh sách map graph sim đã load từ ACS.</summary>
    [HttpGet]
    public ActionResult<List<SimMapInfoDto>> GetMaps() => Ok(_sim.GetKnownMaps());

    /// <summary>Node list của map (kèm rfidTag) để UI teleport AGV lên node.</summary>
    [HttpGet("{mapId}/nodes")]
    public ActionResult<List<SimNodeDto>> GetNodes(string mapId)
    {
        var nodes = _sim.GetMapNodes(mapId);
        if (nodes == null) return NotFound();
        return Ok(nodes);
    }

    /// <summary>Node + edge graph của map đã load (Live Map read-only).</summary>
    [HttpGet("{mapId}/graph")]
    public ActionResult<SimMapGraphDto> GetGraph(string mapId)
    {
        var graph = _sim.GetMapGraph(mapId);
        if (graph == null) return NotFound();
        return Ok(graph);
    }

    /// <summary>Reload map graph từ ACS base URL hiện tại (dùng cho nút Reload maps).</summary>
    [HttpPost("reload")]
    public async Task<IActionResult> ReloadMaps(CancellationToken cancellationToken)
    {
        var result = await _mapLoader.ReloadAsync(cancellationToken);
        return Ok(new
        {
            loaded = result.Loaded,
            error = result.Error,
            maps = _sim.GetKnownMaps()
        });
    }
}
