namespace EventLand.Api.Controllers.Admin;

using EventLand.Api.Extensions;
using EventLand.Application.Common;
using EventLand.Application.Dtos;
using EventLand.Application.Interfaces;
using EventLand.Domain.Exceptions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/admin/events")]
[Authorize(Policy = AppPolicies.RequireOrganizerOrAdmin)]
[Produces("application/json")]
public class AdminEventsController : ControllerBase
{
    private readonly IAdminService _adminService;

    public AdminEventsController(IAdminService adminService)
    {
        _adminService = adminService;
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<EventSummaryDto>>> GetEvents(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10)
    {
        bool isAdmin = User.IsAdmin();
        int? organizerId = isAdmin ? null : User.GetOrganizerId();
        if (!isAdmin && !organizerId.HasValue) return Forbid();

        var result = await _adminService.GetEventsAsync(pageNumber, pageSize, organizerId);
        return Ok(result);
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<EventDetailDto>> GetEventById(int id)
    {
        bool isAdmin = User.IsAdmin();
        int? organizerId = isAdmin ? null : User.GetOrganizerId();
        if (!isAdmin && !organizerId.HasValue) return Forbid();

        try
        {
            var ev = await _adminService.GetEventByIdAsync(id, organizerId);
            return Ok(ev);
        }
        catch (InvalidStateTransitionException ex)
        {
            return Conflict(new { message = ex.Message, code = "STATE_TRANSITION_REJECTED" });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { message = ex.Message });
        }
    }

    [HttpPost]
    [Authorize(Policy = AppPolicies.RequireAdmin)]
    public async Task<ActionResult<EventDetailDto>> CreateEvent([FromBody] CreateAdminEventDto dto)
    {
        if (!User.IsAdmin())
        {
            var orgId = User.GetOrganizerId();
            if (orgId.HasValue && orgId.Value > 0)
            {
                dto = dto with { OrganizerId = orgId.Value };
            }
        }

        var created = await _adminService.CreateEventAsync(dto);
        return CreatedAtAction(nameof(GetEvents), new { id = created.Id }, created);
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = AppPolicies.RequireAdmin)]
    public async Task<ActionResult<EventDetailDto>> UpdateEvent(int id, [FromBody] UpdateAdminEventDto dto)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        if (scopedOrgId.HasValue)
        {
            dto = dto with { OrganizerId = scopedOrgId.Value };
        }

        try
        {
            var updated = await _adminService.UpdateEventAsync(id, dto, scopedOrgId);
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
    }

    [HttpDelete("{id:int}")]
    [Authorize(Policy = AppPolicies.RequireAdmin)]
    public async Task<ActionResult> DeleteEvent(int id)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        var success = await _adminService.DeleteEventAsync(id, scopedOrgId);
        if (!success) return NotFound();
        return NoContent();
    }

    [HttpPatch("{id:int}/close")]
    [Authorize(Policy = AppPolicies.RequireAdmin)]
    public async Task<ActionResult<EventDetailDto>> ToggleClose(int id, [FromQuery] bool isClosed = true)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        try
        {
            var updated = await _adminService.ToggleCloseEventAsync(id, isClosed, scopedOrgId);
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
    }

    [HttpPost("{id:int}/expire")]
    [Authorize(Policy = AppPolicies.RequireAdmin)]
    public async Task<ActionResult<EventDetailDto>> ExpireEvent(int id)
    {
        int? scopedOrgId = User.IsAdmin() ? null : User.GetOrganizerId();
        if (!User.IsAdmin() && !scopedOrgId.HasValue) return Forbid();

        try
        {
            var updated = await _adminService.ExpireEventAsync(id, scopedOrgId);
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
    }
}
