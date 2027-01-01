using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using OnlineContract.Controllers;
using OnlineContract.Helpers;
using Xunit;

namespace OnlineContract.Tests.SqlServer;

/// <summary>
/// Deactivating a product note against SQL Server (bug 14). PUT /api/notes/{id} updates the note row in place with the raw SQL the
/// application uses there - never an INSERT - and the tr_note_SetLastUpdate trigger moves the stamp. A main note stays active in
/// every endpoint that can deactivate a note: PUT /api/notes/{id}, PUT /api/products/{id}/notes and PUT /api/products/{id}/details
/// (the last two run their SQL only against SQL Server). A note keeps its one owner (product or contract), and Set as main leaves
/// exactly one main note, an active one, also when requests run at the same time (ordered with row locks held by the tests).
/// </summary>
public class ProductNotesSqlServerTests : IClassFixture<SqlServerTestDatabase>
{
    private readonly SqlServerTestDatabase _db;

    public ProductNotesSqlServerTests(SqlServerTestDatabase db)
    {
        _db = db;
    }

    private sealed record NoteRow(int Id, int? ProductId, int? ContractId, string Subject, string Comment, bool IsMain, bool IsActive, bool IsDeleted, int Stamp,
        int LastModifiedById, DateTime LastUpdatedDt);

    [SqlServerFact]
    public async Task Deactivate_NonMainNote_UpdatesThatRow_WithoutAnInsert()
    {
        var (product, main, note) = await CreateProductWithNotesAsync();
        var before = await RowAsync(note);
        var notesBefore = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.note");
        var commands = new ConcurrentQueue<string>();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString, commands.Enqueue);
        var (client, userId) = await StaffClientAsync(factory);
        commands.Clear();

        var response = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false, Stamp = before.Stamp });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("success").GetBoolean());
        Assert.Equal(note, body.GetProperty("id").GetInt32());
        var after = await RowAsync(note);
        Assert.False(after.IsActive);
        Assert.Equal(before.Stamp + 1, after.Stamp);
        Assert.Equal(after.Stamp, body.GetProperty("stamp").GetInt32());
        Assert.Equal(userId, after.LastModifiedById);
        Assert.Equal(before with { IsActive = false, Stamp = before.Stamp + 1, LastModifiedById = userId, LastUpdatedDt = after.LastUpdatedDt }, after);
        Assert.Equal(notesBefore, await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.note"));
        Assert.Equal(new[] { main, note }, await NoteIdsAsync(product));
        Assert.True((await RowAsync(main)).IsActive);
        var sql = string.Join("\n", commands);
        Assert.Matches(new Regex(@"UPDATE dbo\.note SET .* WHERE note_id = @pNid AND stamp = @pStamp"), sql);
        Assert.DoesNotMatch(new Regex(@"INSERT\s+(INTO\s+)?(\[?dbo\]?\.)?\[?note\]?\s*\(", RegexOptions.IgnoreCase), sql);
    }

    [SqlServerFact]
    public async Task Deactivate_NonMainNote_InTheBulkEndpoints_UpdatesThatRow_WithoutAnInsert()
    {
        var (product, main, note) = await CreateProductWithNotesAsync();
        var (_, _, otherNote) = await CreateProductWithNotesAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var notesBefore = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.note");

        var bulk = await client.PutAsJsonAsync($"/api/products/{product}/notes",
            new { Update = new[] { new { Id = note, IsActive = false, Stamp = (await RowAsync(note)).Stamp } } });

        Assert.True((await bulk.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        Assert.False((await RowAsync(note)).IsActive);
        Assert.True((await RowAsync(main)).IsActive);
        Assert.True((await RowAsync(otherNote)).IsActive);
        Assert.Equal(new[] { main, note }, await NoteIdsAsync(product));
        Assert.Equal(notesBefore, await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.note"));
    }

    [SqlServerFact]
    public async Task MainNote_StaysActive_InEveryEndpointThatCanDeactivateANote()
    {
        var (product, main, note) = await CreateProductWithNotesAsync();
        var notesBefore = await AllRowsAsync(product);
        var productBefore = await ProductRowAsync(product);
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var stamp = (await RowAsync(main)).Stamp;
        var noteStamp = (await RowAsync(note)).Stamp;
        var update = new[] { new { Id = main, IsActive = false, Stamp = stamp } };
        var productStamp = await _db.ScalarAsync<int>("SELECT stamp FROM dbo.product WHERE product_id = @id;", ("@id", product));

        var single = await client.PutAsJsonAsync($"/api/notes/{main}", new { IsActive = false, Stamp = stamp });
        var singleUnsettingMain = await client.PutAsJsonAsync($"/api/notes/{main}", new { IsActive = false, IsMain = false, Stamp = stamp });
        var singleStale = await client.PutAsJsonAsync($"/api/notes/{main}", new { IsActive = false, IsMain = false, Stamp = stamp + 7 });
        var bulk = await client.PutAsJsonAsync($"/api/products/{product}/notes", new { Update = update });
        var bulkStale = await client.PutAsJsonAsync($"/api/products/{product}/notes", new { Update = new[] { new { Id = main, IsActive = false, Stamp = stamp + 7 } } });
        var bulkMovingMain = await client.PutAsJsonAsync($"/api/products/{product}/notes", new { Update = update, SetMainId = note, SetMainStamp = noteStamp });
        // The other note is changed first, in the same transaction, then the main note is refused
        var bulkSeveralNotes = await client.PutAsJsonAsync($"/api/products/{product}/notes",
            new { Update = new[] { new { Id = note, IsActive = false, Stamp = noteStamp }, new { Id = main, IsActive = false, Stamp = stamp } } });
        var details = await client.PutAsJsonAsync($"/api/products/{product}/details",
            new { Stamp = productStamp, Name = "Renamed in the same request", Notes = new { Update = update, SetMainId = note, SetMainStamp = noteStamp } });

        Assert.Equal(HttpStatusCode.BadRequest, single.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, singleUnsettingMain.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, singleStale.StatusCode);
        foreach (var response in new[] { single, singleUnsettingMain, singleStale, bulk, bulkStale, bulkMovingMain, bulkSeveralNotes, details })
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Equal(NotesController.MainNoteCannotBeDeactivatedMessage, body.GetProperty("message").GetString());
        }
        // Nothing changed: the note rows (flags and stamps), no new note, and the product that the details save had already updated
        Assert.Equal(notesBefore, await AllRowsAsync(product));
        Assert.Equal(productBefore, await ProductRowAsync(product));
    }

    [SqlServerFact]
    public async Task MainNote_IsDeactivatedOnlyByALaterRequest_AfterAnotherNoteWasMadeMain()
    {
        var (product, main, note) = await CreateProductWithNotesAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);

        var setMain = await client.PutAsJsonAsync($"/api/products/{product}/notes", new { SetMainId = note, SetMainStamp = (await RowAsync(note)).Stamp });
        Assert.True((await setMain.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        var deactivate = await client.PutAsJsonAsync($"/api/notes/{main}", new { IsActive = false, Stamp = (await RowAsync(main)).Stamp });

        Assert.True((await deactivate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        var (previousMain, newMain) = (await RowAsync(main), await RowAsync(note));
        Assert.Equal((false, false), (previousMain.IsMain, previousMain.IsActive));
        Assert.Equal((true, true), (newMain.IsMain, newMain.IsActive));
        Assert.Equal(new[] { main, note }, await NoteIdsAsync(product));
    }

    [SqlServerFact]
    public async Task NoteMadeMainByAnotherRequest_IsNotDeactivatedByARequestThatLoadedItBefore()
    {
        var (product, _, note) = await CreateProductWithNotesAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var loadedStamp = (await RowAsync(note)).Stamp;
        var setMain = await client.PutAsJsonAsync($"/api/products/{product}/notes", new { SetMainId = note, SetMainStamp = loadedStamp });
        Assert.True((await setMain.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        var notesBefore = await AllRowsAsync(product);

        var withLoadedStamp = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false, Stamp = loadedStamp });
        var withoutStamp = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false });
        var bulk = await client.PutAsJsonAsync($"/api/products/{product}/notes", new { Update = new[] { new { Id = note, IsActive = false, Stamp = loadedStamp } } });

        foreach (var response in new[] { withLoadedStamp, withoutStamp, bulk })
            Assert.False((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        Assert.Equal(notesBefore, await AllRowsAsync(product));
        Assert.Equal((true, true), ((await RowAsync(note)).IsMain, (await RowAsync(note)).IsActive));
    }

    [SqlServerFact]
    public async Task MainNote_LinkedToAContract_CannotBeDeactivatedThroughTheContractNotes()
    {
        // A note with a product and a contract can no longer be made (see AnUpdate_NeverChangesTheOwnerOfANote), but one saved
        // before is reached by the contract notes endpoint too
        var (product, main, _) = await CreateProductWithNotesAsync();
        var contract = await InsertContractAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        await _db.ExecuteAsync("UPDATE dbo.note SET contract_id = @contract WHERE note_id = @id;", ("@contract", contract), ("@id", main));
        var before = await RowAsync(main);
        Assert.Equal((product, contract), (before.ProductId, before.ContractId));

        var response = await client.PutAsJsonAsync($"/api/contracts/{contract}/notes", new { Update = new[] { new { Id = main, IsActive = false, Stamp = before.Stamp } } });

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal(NotesController.MainNoteCannotBeDeactivatedMessage, body.GetProperty("message").GetString());
        Assert.Equal(before, await RowAsync(main));
        Assert.Equal(2, (await NoteIdsAsync(product)).Length);
    }

    [SqlServerFact]
    public async Task Deactivate_WithAStaleOrMissingStamp_ChangesNothing()
    {
        var (product, _, note) = await CreateProductWithNotesAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var loadedStamp = (await RowAsync(note)).Stamp;
        // Another user changes the note after it was loaded; the trigger moves the stamp
        await _db.ExecuteAsync("UPDATE dbo.note SET comment = N'newer comment' WHERE note_id = @id;", ("@id", note));
        var newer = await RowAsync(note);
        Assert.Equal(loadedStamp + 1, newer.Stamp);

        var stale = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false, Stamp = loadedStamp });
        var missing = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false });

        foreach (var response in new[] { stale, missing })
        {
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Contains("another user has changed it", body.GetProperty("message").GetString());
        }
        Assert.Equal(newer, await RowAsync(note));
        Assert.Equal(2, (await NoteIdsAsync(product)).Length);
    }

    [SqlServerFact]
    public async Task AnUpdate_NeverChangesTheOwnerOfANote()
    {
        // A note belongs to the one product or contract it was created for: POST /api/notes takes exactly one, and every page shows
        // the owner of a saved note read-only. PUT /api/notes/{id} may neither add a second owner nor move the note or take its owner away.
        var (product, main, note) = await CreateProductWithNotesAsync();
        var (otherProduct, _, _) = await CreateProductWithNotesAsync();
        var contract = await InsertContractAsync();
        var contractNote = await InsertContractNoteAsync(contract);
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var ids = new[] { main, note, contractNote };
        var before = await RowsAsync(ids);
        var stamp = before.ToDictionary(r => r.Id, r => r.Stamp);
        var notesBefore = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.note;");

        var changes = new (string Case, int Note, object Body)[]
        {
            ("a product note gets a contract", note, new { ContractId = contract, Stamp = stamp[note] }),
            ("a contract note gets a product", contractNote, new { ProductId = product, Stamp = stamp[contractNote] }),
            ("a product note moves to another product", note, new { ProductId = otherProduct, Stamp = stamp[note] }),
            ("a product note moves to a contract", note, new { ProductId = 0, ContractId = contract, Stamp = stamp[note] }),
            ("the main note moves to a contract", main, new { ProductId = 0, ContractId = contract, Stamp = stamp[main] }),
            ("a contract note loses its contract", contractNote, new { ContractId = 0, Stamp = stamp[contractNote] }),
            ("a product note loses its product", note, new { ProductId = 0, Stamp = stamp[note] })
        };
        foreach (var (name, id, body) in changes)
        {
            var response = await client.PutAsJsonAsync($"/api/notes/{id}", body);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{name}: HTTP {(int)response.StatusCode} {json}");
            Assert.Equal(NotesController.NoteOwnerCannotChangeMessage, json.GetProperty("message").GetString());
        }
        Assert.Equal(before, await RowsAsync(ids));
        Assert.Equal(notesBefore, await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.note;"));

        // Changes that keep the owner still work: the Product page sends no owner, the contract page its own contract and ProductId null
        var productPage = await client.PutAsJsonAsync($"/api/notes/{note}", new { Subject = "Edited subject", Stamp = stamp[note] });
        var contractPage = await client.PutAsJsonAsync($"/api/notes/{contractNote}",
            new { Subject = "Edited", Comment = "Edited comment", ContractId = contract, ProductId = (int?)null, IsActive = true });
        Assert.True((await productPage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        Assert.True((await contractPage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        var (editedNote, editedContractNote) = (await RowAsync(note), await RowAsync(contractNote));
        Assert.Equal((product, (int?)null, "Edited subject", stamp[note] + 1), (editedNote.ProductId, editedNote.ContractId, editedNote.Subject, editedNote.Stamp));
        Assert.Equal(((int?)null, contract, "Edited comment"), (editedContractNote.ProductId, editedContractNote.ContractId, editedContractNote.Comment));
        Assert.Equal(notesBefore, await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.note;"));
    }

    [SqlServerFact]
    public async Task PutNote_CannotMakeASecondMainNote()
    {
        // Set as main (SetMainId) also unsets the previous main note; PUT /api/notes/{id} only changes the one note
        var (product, main, note) = await CreateProductWithNotesAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var notesBefore = await AllRowsAsync(product);

        var response = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsMain = true, Stamp = (await RowAsync(note)).Stamp });

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"HTTP {(int)response.StatusCode} {json}");
        Assert.Equal(NotesController.UseSetMainMessage, json.GetProperty("message").GetString());
        Assert.Equal(notesBefore, await AllRowsAsync(product));
        Assert.Equal(new[] { main }, await MainNoteIdsAsync(product));
    }

    [SqlServerFact]
    public async Task SetMain_OnlyMakesAnActiveNoteOfTheSameProductMain_InBothProductEndpoints()
    {
        var (product, _, note) = await CreateProductWithNotesAsync();
        var (otherProduct, _, otherNote) = await CreateProductWithNotesAsync();
        await _db.ExecuteAsync("UPDATE dbo.note SET is_active = 0 WHERE note_id = @id;", ("@id", note));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var (notesBefore, otherNotesBefore, productBefore) = (await AllRowsAsync(product), await AllRowsAsync(otherProduct), await ProductRowAsync(product));
        var (inactiveStamp, otherStamp, productStamp) = ((await RowAsync(note)).Stamp, (await RowAsync(otherNote)).Stamp, await ProductStampAsync(product));
        var missing = await _db.ScalarAsync<int>("SELECT MAX(note_id) + 1000 FROM dbo.note;");
        const string inactive = "Cannot set an inactive note as main. Please activate the note first and try again.";
        const string notFound = "The selected note was not found. Please refresh and try again.";
        object Details(int target, int targetStamp) => new { Stamp = productStamp, Notes = new { SetMainId = target, SetMainStamp = targetStamp } };

        var requests = new (string Case, string Url, object Body, string Message)[]
        {
            ("details: an inactive note", $"/api/products/{product}/details", Details(note, inactiveStamp), inactive),
            ("details: a note of another product", $"/api/products/{product}/details", Details(otherNote, otherStamp), notFound),
            ("details: a missing note", $"/api/products/{product}/details", Details(missing, 0), notFound),
            ("notes: an inactive note", $"/api/products/{product}/notes", new { SetMainId = note, SetMainStamp = inactiveStamp }, inactive),
            ("notes: a note of another product", $"/api/products/{product}/notes", new { SetMainId = otherNote, SetMainStamp = otherStamp }, notFound)
        };
        foreach (var (name, url, body, message) in requests)
        {
            var json = await (await client.PutAsJsonAsync(url, body)).Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(json.GetProperty("success").GetBoolean(), $"{name}: {json}");
            Assert.Equal(message, json.GetProperty("message").GetString());
        }
        // The main note was not unset, no other note became main, and the product the details save had changed is as before
        Assert.Equal(notesBefore, await AllRowsAsync(product));
        Assert.Equal(otherNotesBefore, await AllRowsAsync(otherProduct));
        Assert.Equal(productBefore, await ProductRowAsync(product));
    }

    [SqlServerFact]
    public async Task SetMain_LeavesOneMainNote_AlsoWhenTheCurrentMainNoteIsSavedInTheSameRequest()
    {
        // The Product page sends every saved note with the details, so the current main note is in the same request as SetMainId
        foreach (var endpoint in new[] { "notes", "details" })
        {
            var (product, main, note) = await CreateProductWithNotesAsync();
            await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
            var (client, _) = await StaffClientAsync(factory);
            var (mainStamp, noteStamp) = ((await RowAsync(main)).Stamp, (await RowAsync(note)).Stamp);
            var notes = new
            {
                Update = new[]
                {
                    new { Id = main, Comment = "Main comment", IsActive = true, Stamp = mainStamp },
                    new { Id = note, Comment = "Other comment", IsActive = true, Stamp = noteStamp }
                },
                SetMainId = note,
                SetMainStamp = noteStamp
            };

            var response = endpoint == "notes"
                ? await client.PutAsJsonAsync($"/api/products/{product}/notes", notes)
                : await client.PutAsJsonAsync($"/api/products/{product}/details", new { Stamp = await ProductStampAsync(product), Notes = notes });

            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(json.GetProperty("success").GetBoolean(), $"{endpoint}: {json}");
            Assert.True(new[] { note }.SequenceEqual(await MainNoteIdsAsync(product)), $"{endpoint}: main notes [{string.Join(", ", await MainNoteIdsAsync(product))}]");
            Assert.Equal(new[] { main, note }, await NoteIdsAsync(product));
        }
    }

    [SqlServerFact]
    public async Task ProductDetails_SetMainId_IsRefusedWithoutTheNoteStampOrWithAnOlderOne_AndChangesNothing()
    {
        // Both users load the product. B makes the other note main with Set as main, which does not change the product stamp; A then
        // saves the details (with a rename) and the main note A had chosen before: without the note stamp, or with the one A loaded.
        var (product, main, note) = await CreateProductWithNotesAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var (loadedMainStamp, productStamp) = ((await RowAsync(main)).Stamp, await ProductStampAsync(product));
        var setMain = await client.PutAsJsonAsync($"/api/products/{product}/notes", new { SetMainId = note, SetMainStamp = (await RowAsync(note)).Stamp });
        Assert.True((await setMain.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        Assert.Equal(productStamp, await ProductStampAsync(product));
        var (notesBefore, productBefore) = (await AllRowsAsync(product), await ProductRowAsync(product));

        var outdated = new (string Case, object Notes)[]
        {
            ("without SetMainStamp", new { SetMainId = main }),
            ("with the stamp loaded before", new { SetMainId = main, SetMainStamp = loadedMainStamp })
        };
        foreach (var (name, notes) in outdated)
        {
            var response = await client.PutAsJsonAsync($"/api/products/{product}/details", new { Stamp = productStamp, Name = "Outdated rename", Notes = notes });
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(json.GetProperty("success").GetBoolean(), $"{name}: {json}");
            Assert.Equal($"Your changes to note {main} cannot be saved because another user has changed it. You need to discard your changes and reapply them.",
                json.GetProperty("message").GetString());
        }
        // B's main note is kept, and nothing of the refused requests remains: note rows with their stamps, and the product (no rename)
        Assert.Equal(new[] { note }, await MainNoteIdsAsync(product));
        Assert.Equal(notesBefore, await AllRowsAsync(product));
        Assert.Equal(productBefore, await ProductRowAsync(product));
    }

    [SqlServerFact]
    public async Task ProductDetails_WithTheCurrentNoteStamp_MakeThatNoteMain_AndSaveTheDetailsTogether()
    {
        var (product, main, note) = await CreateProductWithNotesAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var (productStamp, noteBefore) = (await ProductStampAsync(product), await RowAsync(note));

        var response = await client.PutAsJsonAsync($"/api/products/{product}/details",
            new { Stamp = productStamp, Name = "Renamed with a new main note", Notes = new { SetMainId = note, SetMainStamp = noteBefore.Stamp } });

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("success").GetBoolean(), json.ToString());
        Assert.Equal(new[] { note }, await MainNoteIdsAsync(product));
        var (previousMain, newMain) = (await RowAsync(main), await RowAsync(note));
        Assert.Equal((false, true), (previousMain.IsMain, previousMain.IsActive));
        Assert.Equal((true, true, noteBefore.Stamp + 1), (newMain.IsMain, newMain.IsActive, newMain.Stamp));
        Assert.StartsWith("Renamed with a new main note|", await ProductRowAsync(product));
        Assert.Equal(productStamp + 1, await ProductStampAsync(product));
        Assert.Equal(new[] { main, note }, await NoteIdsAsync(product));
    }

    [SqlServerFact]
    public async Task SetMain_DoesNotMakeANoteMain_ThatAnotherRequestDeactivatedMeanwhile()
    {
        // Set as main checks the note when it starts and makes it main at the end. Another user deactivates the note in between: the
        // request is held at the current main note, locked by an open transaction, until the note has been deactivated.
        var (product, main, note) = await CreateProductWithNotesAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var loadedStamp = (await RowAsync(note)).Stamp;
        var mainBefore = await RowAsync(main);
        Task<HttpResponseMessage> setMain;
        var (connection, transaction) = await LockNoteAsync(main);
        await using (connection)
        {
            setMain = client.PutAsJsonAsync($"/api/products/{product}/notes", new { SetMainId = note, SetMainStamp = loadedStamp });
            await WaitForRequestsWaitingForALockAsync(1);
            await _db.ExecuteAsync("UPDATE dbo.note SET is_active = 0 WHERE note_id = @id;", ("@id", note));
            await transaction.RollbackAsync();
        }

        var json = await (await setMain).Content.ReadFromJsonAsync<JsonElement>();
        var (previousMain, deactivated) = (await RowAsync(main), await RowAsync(note));
        Assert.True((deactivated.IsMain, deactivated.IsActive) == (false, false), $"the deactivated note: main {deactivated.IsMain}, active {deactivated.IsActive}; {json}");
        // The request rolled back completely (the main note it had unset is as before, stamp included), and only the other user's
        // change moved the stamp of the deactivated note
        Assert.Equal(mainBefore, previousMain);
        Assert.Equal(loadedStamp + 1, deactivated.Stamp);
        Assert.False(json.GetProperty("success").GetBoolean());
        Assert.Contains("another user has changed it", json.GetProperty("message").GetString());
    }

    [SqlServerFact]
    public async Task TwoSetMainRequestsAtTheSameTime_LeaveOneMainNote()
    {
        // Both requests start before either has finished: they are held at the current main note, locked by an open transaction
        var product = await InsertProductAsync();
        var first = await InsertNoteAsync(product, isMain: false);
        var second = await InsertNoteAsync(product, isMain: false);
        var main = await InsertNoteAsync(product, isMain: true);
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var (client, _) = await StaffClientAsync(factory);
        var (firstStamp, secondStamp) = ((await RowAsync(first)).Stamp, (await RowAsync(second)).Stamp);
        Task<HttpResponseMessage> setFirst, setSecond;
        var (connection, transaction) = await LockNoteAsync(main);
        await using (connection)
        {
            setFirst = client.PutAsJsonAsync($"/api/products/{product}/notes", new { SetMainId = first, SetMainStamp = firstStamp });
            await WaitForRequestsWaitingForALockAsync(1);
            setSecond = client.PutAsJsonAsync($"/api/products/{product}/notes", new { SetMainId = second, SetMainStamp = secondStamp });
            await WaitForRequestsWaitingForALockAsync(2);
            await transaction.RollbackAsync();
        }

        var answers = new[] { await (await setFirst).Content.ReadFromJsonAsync<JsonElement>(), await (await setSecond).Content.ReadFromJsonAsync<JsonElement>() };
        var mains = await MainNoteIdsAsync(product);
        Assert.True(mains.Length == 1, $"main notes [{string.Join(", ", mains)}]; answers {string.Join(" | ", answers)}");
        Assert.All(answers, a => Assert.True(a.GetProperty("success").GetBoolean(), a.ToString()));
        Assert.Equal(new[] { second }, mains);
    }

    #region Helpers

    private Task<int> InsertProductAsync() => _db.ScalarAsync<int>(@"
        INSERT dbo.product (name, input_user_id, last_modified_by_id, is_active, is_deleted)
        OUTPUT INSERTED.product_id VALUES (N'IT notes product', 2, 2, 1, 0);");

    private Task<int> ProductStampAsync(int product) => _db.ScalarAsync<int>("SELECT stamp FROM dbo.product WHERE product_id = @id;", ("@id", product));

    private Task<int> InsertContractAsync() => _db.ScalarAsync<int>(@"
        INSERT dbo.contract (input_user_id, contract_state, last_modified_by_id, amount, amt_matched, is_active, is_deleted)
        OUTPUT INSERTED.contract_id VALUES (2, @state, 2, 100, 0, 1, 0);", ("@state", (int)ContractState.Submitted));

    private Task<int> InsertContractNoteAsync(int contract) => _db.ScalarAsync<int>(@"
        INSERT dbo.note (contract_id, subject, comment, is_main, is_active, input_user_id, last_modified_by_id)
        OUTPUT INSERTED.note_id VALUES (@contract, N'Contract subject', N'Contract comment', 0, 1, 2, 2);", ("@contract", contract));

    private async Task<int[]> MainNoteIdsAsync(int product) => (await AllRowsAsync(product)).Where(r => r.IsMain && !r.IsDeleted).Select(r => r.Id).ToArray();

    private async Task<List<NoteRow>> RowsAsync(IEnumerable<int> ids)
    {
        var rows = new List<NoteRow>();
        foreach (var id in ids) rows.Add(await RowAsync(id));
        return rows;
    }

    // An open transaction that changed the note row keeps it locked until the transaction ends; a request that needs the row waits
    // until then, which puts the concurrent changes of a test in a fixed order
    private async Task<(SqlConnection Connection, SqlTransaction Transaction)> LockNoteAsync(int note)
    {
        var connection = await _db.OpenAsync();
        var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE dbo.note SET comment = comment WHERE note_id = @id;";
        command.Parameters.AddWithValue("@id", note);
        await command.ExecuteNonQueryAsync();
        return (connection, transaction);
    }

    private async Task WaitForRequestsWaitingForALockAsync(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (await _db.ScalarAsync<int>("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id <> 0 AND database_id = DB_ID();") < count)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"{count} request(s) did not start waiting for a lock.");
            await Task.Delay(50);
        }
    }

    private async Task<(HttpClient Client, int UserId)> StaffClientAsync(SqlServerWebAppFactory factory)
    {
        var (id, code) = await _db.CreateUserAsync(roleId: (int)UserRole.Manager);
        return (await SqlServerTestDatabase.LoginAsync(factory, code), id);
    }

    private async Task<(int Product, int Main, int Note)> CreateProductWithNotesAsync()
    {
        var product = await InsertProductAsync();
        var main = await InsertNoteAsync(product, isMain: true);
        var note = await InsertNoteAsync(product, isMain: false);
        return (product, main, note);
    }

    private Task<int> InsertNoteAsync(int product, bool isMain) => _db.ScalarAsync<int>(@"
        INSERT dbo.note (product_id, subject, comment, is_main, is_active, input_user_id, last_modified_by_id)
        OUTPUT INSERTED.note_id VALUES (@product, @subject, @comment, @main, 1, 2, 2);",
        ("@product", product), ("@subject", isMain ? "Main subject" : "Other subject"), ("@comment", isMain ? "Main comment" : "Other comment"), ("@main", isMain));

    private Task<string?> ProductRowAsync(int product) => _db.ScalarAsync<string>(@"
        SELECT CONCAT(name, '|', is_active, '|', is_deleted, '|', stamp, '|', last_modified_by_id, '|', CONVERT(varchar(30), last_updated_dt, 126))
        FROM dbo.product WHERE product_id = @id;", ("@id", product));

    // Every note row of the product, removed ones included: a second (duplicate) note would show up here
    private async Task<int[]> NoteIdsAsync(int product) => (await AllRowsAsync(product)).Select(r => r.Id).ToArray();

    private async Task<NoteRow> RowAsync(int note) =>
        (await ReadRowsAsync("WHERE note_id = @id", ("@id", note))).Single();

    private Task<List<NoteRow>> AllRowsAsync(int product) => ReadRowsAsync("WHERE product_id = @id", ("@id", product));

    private async Task<List<NoteRow>> ReadRowsAsync(string where, (string Name, object Value) parameter)
    {
        await using var connection = await _db.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $@"SELECT note_id, product_id, contract_id, subject, comment, is_main, is_active, is_deleted, stamp, last_modified_by_id, last_updated_dt
                                 FROM dbo.note {where} ORDER BY note_id;";
        command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        var rows = new List<NoteRow>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add(new NoteRow(reader.GetInt32(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetInt32(2),
                reader.GetString(3), reader.GetString(4), reader.GetBoolean(5), reader.GetBoolean(6), reader.GetBoolean(7), reader.GetInt32(8),
                reader.GetInt32(9), reader.GetDateTime(10)));
        return rows;
    }

    #endregion
}
