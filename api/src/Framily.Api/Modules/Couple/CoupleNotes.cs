using Framily.Api.Modules.Lists;
using Framily.Api.Modules.Spaces;
using Framily.Api.Shared.Audit;
using Framily.Api.Shared.Persistence;
using Framily.Api.Shared.Web;
using Microsoft.EntityFrameworkCore;

namespace Framily.Api.Modules.Couple;

public sealed partial class CoupleModule
{
    private sealed record ParsedNote(string? Title, string Body, NoteVisibility Visibility);

    private static IQueryable<CoupleNote> NotesVisibleTo(FramilyDbContext db, Guid spaceId, Guid viewerId) =>
        db.CoupleNotes.Where(note => note.SpaceId == spaceId && (note.Visibility == NoteVisibility.Shared || note.AuthorId == viewerId));

    private static (ParsedNote? Value, ValidationFailure Failure) ParseNote(PrivateNoteRequest request, NoteVisibility fallback)
    {
        var failure = new ValidationFailure();
        var title = InputText.Clean(request.Title);
        if (title is not null)
        {
            CheckText(failure, "title", title, 0, CoupleRules.MaxNoteTitleLength, "The title");
        }

        var body = request.Body?.Trim();
        CheckText(failure, "body", body, 1, CoupleRules.MaxNoteBodyLength, "The note");

        var visibility = fallback;
        if (request.Visibility is not null && !TryEnum(request.Visibility, out visibility))
        {
            failure.Add("visibility", "The visibility must be Mine or Shared.");
        }

        return failure.Any ? (null, failure) : (new ParsedNote(title, body!, visibility), failure);
    }

    private static async Task<IResult> CreateNoteAsync(
        Guid id, PrivateNoteRequest request, HttpContext http, FramilyDbContext db, CoupleViews views, CoupleNoteVault vault,
        IAuditLog audit, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var (parsed, failure) = ParseNote(request, NoteVisibility.Mine);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        if (await db.CoupleNotes.CountAsync(note => note.SpaceId == id && note.AuthorId == membership.UserId, cancellationToken) >= CoupleRules.MaxNotesPerAuthor)
        {
            return SpaceProblems.Problem(StatusCodes.Status409Conflict, "limit_reached", $"You can keep at most {CoupleRules.MaxNotesPerAuthor} notes.");
        }

        var note = new CoupleNote
        {
            Id = Guid.NewGuid(),
            SpaceId = id,
            AuthorId = membership.UserId,
            TitleCipher = parsed.Title is null ? null : vault.Seal(parsed.Title),
            BodyCipher = vault.Seal(parsed.Body),
            Visibility = parsed.Visibility,
            CreatedAt = clock.GetUtcNow(),
        };
        db.CoupleNotes.Add(note);
        await db.SaveChangesAsync(cancellationToken);
        if (note.Visibility == NoteVisibility.Shared)
        {
            await AuditAsync(audit, "couple.note.shared", membership.UserId, id, "Note", note.Id, null, cancellationToken);
        }

        return Results.Created($"/api/spaces/{id}/couple/notes/{note.Id}", (await views.NotesAsync(id, [note], membership.UserId, cancellationToken))[0]);
    }

    private static async Task<IResult> ListNotesAsync(
        Guid id, string? visibility, string? cursor, int? limit, HttpContext http, FramilyDbContext db, CoupleViews views, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var query = NotesVisibleTo(db, id, membership.UserId).AsNoTracking();
        if (visibility is not null)
        {
            if (!TryEnum(visibility, out NoteVisibility wanted))
            {
                return ValidationFailure.Single("visibility", "The visibility must be Mine or Shared.");
            }

            query = query.Where(note => note.Visibility == wanted);
        }

        if (cursor is not null)
        {
            if (!ListCursor.TryDecode(cursor, out var createdAt, out var lastId))
            {
                return KeysetCursor.InvalidCursor();
            }

            query = query.Where(note => note.CreatedAt < createdAt || (note.CreatedAt == createdAt && note.Id.CompareTo(lastId) < 0));
        }

        var take = KeysetCursor.ClampLimit(limit);
        var rows = await query.OrderByDescending(note => note.CreatedAt).ThenByDescending(note => note.Id).Take(take + 1).ToListAsync(cancellationToken);
        var page = rows.Take(take).ToList();
        var next = rows.Count > take ? ListCursor.Encode(page[^1].CreatedAt, page[^1].Id) : null;
        return Results.Ok(new CursorPage<PrivateNoteView>(await views.NotesAsync(id, page, membership.UserId, cancellationToken), next));
    }

    private static async Task<IResult> GetNoteAsync(Guid id, Guid noteId, HttpContext http, FramilyDbContext db, CoupleViews views, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var note = await NotesVisibleTo(db, id, membership.UserId).AsNoTracking().FirstOrDefaultAsync(row => row.Id == noteId, cancellationToken);
        return note is null ? SpaceProblems.NotFound() : Results.Ok((await views.NotesAsync(id, [note], membership.UserId, cancellationToken))[0]);
    }

    private static async Task<IResult> UpdateNoteAsync(
        Guid id, Guid noteId, PrivateNoteRequest request, HttpContext http, FramilyDbContext db, CoupleViews views, CoupleNoteVault vault,
        IAuditLog audit, TimeProvider clock, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var note = await NotesVisibleTo(db, id, membership.UserId).FirstOrDefaultAsync(row => row.Id == noteId, cancellationToken);
        if (note is null)
        {
            return SpaceProblems.NotFound();
        }

        if (note.AuthorId != membership.UserId)
        {
            return SpaceProblems.Forbidden();
        }

        var (parsed, failure) = ParseNote(request, note.Visibility);
        if (parsed is null)
        {
            return failure.ToResult();
        }

        var becameShared = note.Visibility == NoteVisibility.Mine && parsed.Visibility == NoteVisibility.Shared;
        note.TitleCipher = parsed.Title is null ? null : vault.Seal(parsed.Title);
        note.BodyCipher = vault.Seal(parsed.Body);
        note.Visibility = parsed.Visibility;
        note.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        if (becameShared)
        {
            await AuditAsync(audit, "couple.note.shared", membership.UserId, id, "Note", note.Id, null, cancellationToken);
        }

        return Results.Ok((await views.NotesAsync(id, [note], membership.UserId, cancellationToken))[0]);
    }

    private static async Task<IResult> DeleteNoteAsync(Guid id, Guid noteId, HttpContext http, FramilyDbContext db, CancellationToken cancellationToken)
    {
        var membership = http.GetSpaceMembership();
        var note = await NotesVisibleTo(db, id, membership.UserId).AsNoTracking().FirstOrDefaultAsync(row => row.Id == noteId, cancellationToken);
        if (note is null)
        {
            return SpaceProblems.NotFound();
        }

        if (note.AuthorId != membership.UserId)
        {
            return SpaceProblems.Forbidden();
        }

        await db.CoupleNotes.Where(row => row.Id == noteId && row.AuthorId == membership.UserId).ExecuteDeleteAsync(cancellationToken);
        return Results.NoContent();
    }
}
