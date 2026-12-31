using ACS.Simulator.API.Services;
using Microsoft.AspNetCore.Mvc;

namespace ACS.Simulator.API.Controllers;

/// <summary>Giám sát VDA5050 ở cấp fleet (các finding sinh ra từ order/instantActions ACS gửi xuống AGV).</summary>
[ApiController]
[Route("api/simulator/conformance")]
public class ConformanceController : ControllerBase
{
    private readonly SimulatorService _sim;
    public ConformanceController(SimulatorService sim) => _sim = sim;

    /// <summary>Lịch sử finding VDA5050; lọc ?agvId=, ?ruleId=, ?severity=, ?limit=.</summary>
    [HttpGet("findings")]
    public IActionResult GetFindings(
        [FromQuery] string? agvId = null,
        [FromQuery] string? ruleId = null,
        [FromQuery] string? severity = null,
        [FromQuery] int limit = 1000)
        => Ok(_sim.GetConformanceFindings(agvId, ruleId, severity, limit));

    /// <summary>Raw payload + state AGV lưu kèm một finding.</summary>
    [HttpGet("incidents/{incidentId}")]
    public IActionResult GetIncident(string incidentId)
    {
        var incident = _sim.GetConformanceIncident(incidentId);
        return incident is null ? NotFound() : Ok(incident);
    }

    /// <summary>Xóa lịch sử finding (file JSONL + bộ nhớ).</summary>
    [HttpDelete("findings")]
    public IActionResult ClearFindings()
    {
        _sim.ClearConformanceFindings();
        return Ok(new { cleared = true });
    }
}
