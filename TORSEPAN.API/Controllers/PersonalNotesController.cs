using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TORSEPAN.Domain.Entities;
using TORSEPAN.Infrastructure.Persistence;

namespace TORSEPAN.API.Controllers;

[ApiController, Authorize, Route("api/me/notes")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class PersonalNotesController(TORSEPANDbContext db) : ControllerBase
{
    private IQueryable<PersonalNote> OwnedNotes(Guid userId) =>
        db.PersonalNotes.Where(note => note.UserId == userId);

    private bool TryGetUserId(out Guid id) =>
        Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out id) && id != Guid.Empty;

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var notes = await OwnedNotes(userId).AsNoTracking()
            .OrderByDescending(note => note.UpdatedUtc).ThenBy(note => note.Id)
            .Select(note => new NoteResponse(note.Id, note.Title, note.Body, note.UpdatedUtc, note.Version))
            .ToListAsync(ct);
        return Ok(notes);
    }

    [HttpPost]
    public async Task<IActionResult> Create(NoteRequest request, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (string.IsNullOrWhiteSpace(request.Body)) return BadRequest();

        var note = new PersonalNote(userId, request.Title?.Trim() ?? "", request.Body);
        db.PersonalNotes.Add(note);
        await db.SaveChangesAsync(ct);
        return StatusCode(StatusCodes.Status201Created, ToResponse(note));
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, NoteRequest request, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        if (string.IsNullOrWhiteSpace(request.Body)) return BadRequest();

        var note = await OwnedNotes(userId).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (note is null) return NotFound();
        if (note.Version != request.Version) return Conflict();

        note.Edit(request.Title?.Trim() ?? "", request.Body);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
        return Ok(ToResponse(note));
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, [FromQuery] Guid version, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var note = await OwnedNotes(userId).SingleOrDefaultAsync(x => x.Id == id, ct);
        if (note is null) return NotFound();
        if (note.Version != version) return Conflict();

        db.PersonalNotes.Remove(note);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
        return NoContent();
    }

    private static NoteResponse ToResponse(PersonalNote note) =>
        new(note.Id, note.Title, note.Body, note.UpdatedUtc, note.Version);

    public sealed record NoteRequest([MaxLength(120)] string? Title,
        [Required, MaxLength(12000)] string Body, Guid? Version);
    public sealed record NoteResponse(Guid Id, string Title, string Body, DateTime UpdatedUtc, Guid Version);
}
