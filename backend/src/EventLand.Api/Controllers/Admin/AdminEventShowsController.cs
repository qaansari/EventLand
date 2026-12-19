namespace EventLand.Api.Controllers.Admin;

using EventLand.Api.Extensions;
using EventLand.Application.Common;
using EventLand.Application.Dtos;
using EventLand.Application.Interfaces;
using EventLand.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/admin/event-shows")]
[Authorize(Policy = AppPolicies.RequireOrganizerOrAdmin)]
[Produces("application/json")]
public class AdminEventShowsController : ControllerBase
{
    private readonly IAdminService _adminService;

    public AdminEventShowsController(IAdminService adminService)
    {
        _adminService = adminService;
    }

    [HttpGet]
    public async Task<ActionResult<List<EventShowDto>>> GetEventShows([FromQuery] int? eventId = null)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        var shows = await _adminService.GetEventShowsAsync(eventId, scopedOrgId);
        return Ok(shows);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<EventShowDto>> GetEventShow(int id)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        var show = await _adminService.GetEventShowByIdAsync(id, scopedOrgId);
        if (show is null) return NotFound();
        return Ok(show);
    }

    [HttpPost]
    public async Task<ActionResult<EventShowDto>> CreateEventShow([FromBody] CreateEventShowDto dto)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        try
        {
            var created = await _adminService.CreateEventShowAsync(dto, scopedOrgId);
            return Ok(created);
        }
        catch (InvalidStateTransitionException ex)
        {
            return Conflict(new { message = ex.Message, code = "STATE_TRANSITION_REJECTED" });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPut("{id:int}")]
    public async Task<ActionResult<EventShowDto>> UpdateEventShow(int id, [FromBody] UpdateEventShowDto dto)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        try
        {
            var updated = await _adminService.UpdateEventShowAsync(id, dto, scopedOrgId);
            return Ok(updated);
        }
        catch (InvalidStateTransitionException ex)
        {
            return Conflict(new { message = ex.Message, code = "STATE_TRANSITION_REJECTED" });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpDelete("{id:int}")]
    public async Task<ActionResult> DeleteEventShow(int id)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        var success = await _adminService.DeleteEventShowAsync(id, scopedOrgId);
        if (!success) return NotFound();
        return NoContent();
    }

    [HttpPatch("{id:int}/close")]
    public async Task<ActionResult<EventShowDto>> ToggleClose(int id, [FromQuery] bool isClosed = true)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        try
        {
            var updated = await _adminService.ToggleCloseEventShowAsync(id, isClosed, scopedOrgId);
            return Ok(updated);
        }
        catch (InvalidStateTransitionException ex)
        {
            return Conflict(new { message = ex.Message, code = "STATE_TRANSITION_REJECTED" });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost("{id:int}/expire")]
    public async Task<ActionResult<EventShowDto>> ExpireEventShow(int id)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        try
        {
            var updated = await _adminService.ExpireEventShowAsync(id, scopedOrgId);
            return Ok(updated);
        }
        catch (InvalidStateTransitionException ex)
        {
            return Conflict(new { message = ex.Message, code = "STATE_TRANSITION_REJECTED" });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }
}
