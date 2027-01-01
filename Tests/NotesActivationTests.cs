using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Controllers;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests
{
    public class NotesActivationTests : IClassFixture<WebAppFactory>
    {
        private readonly WebAppFactory _factory;
        public NotesActivationTests(WebAppFactory factory) { _factory = factory; }

        [Fact]
        public async System.Threading.Tasks.Task Create_And_Toggle_Note_Active_State()
        {
            var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
            if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie!, ".OnlineContract.Auth"));

            // Create a product-linked note
            var createResp = await client.PostAsJsonAsync("/api/notes", new { Subject = "Test", Comment = "Test comment", ProductId = 100 });
            createResp.EnsureSuccessStatusCode();
            var created = await createResp.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>();
            int id = (int)created!["id"]!;

            // Toggle deactivate via PUT, with the stamp the note was loaded with (as the Notes page does; a product note is not
            // deactivated without it)
            var loaded = await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>($"/api/notes/{id}");
            var updResp = await client.PutAsJsonAsync($"/api/notes/{id}", new { IsActive = false, Stamp = (int)loaded!["stamp"]! });
            updResp.EnsureSuccessStatusCode();

            // Verify via list filter
            var list1 = await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/api/notes?productId=100&page=1&pageSize=50");
            var found = list1!["items"]!.AsArray().First(x => (int)x!.AsObject()["id"]! == id)!.AsObject();
            Assert.False((bool)found["isActive"]!);

            // Reactivate
            var updResp2 = await client.PutAsJsonAsync($"/api/notes/{id}", new { IsActive = true });
            updResp2.EnsureSuccessStatusCode();
            var list2 = await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/api/notes?productId=100&page=1&pageSize=50");
            var found2 = list2!["items"]!.AsArray().First(x => (int)x!.AsObject()["id"]! == id)!.AsObject();
            Assert.True((bool)found2["isActive"]!);
        }

        [Fact]
        public async System.Threading.Tasks.Task Customer_CannotUseNotesApi()
        {
            var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("testuser2", "Password1");
            if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie!, ".OnlineContract.Auth"));

            // testuser2 does not own contract 500 and is not staff.
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.GetAsync("/api/notes?contractId=500&page=1&pageSize=50")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/notes", new { Subject = "x", Comment = "y", ContractId = 500 })).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/notes/1", new { Comment = "changed" })).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Forbidden, (await client.GetAsync("/api/notes/1")).StatusCode);
        }

        [Fact]
        public async System.Threading.Tasks.Task Worker_CanCreateNotes()
        {
            var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("worker", "Password1");
            if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie!, ".OnlineContract.Auth"));
            var resp = await client.PostAsJsonAsync("/api/notes", new { Subject = "Worker note", Comment = "ok", ProductId = 100 });
            resp.EnsureSuccessStatusCode();
            var created = await resp.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>();
            Assert.True((bool)created!["success"]!);
        }

        [Fact]
        public async System.Threading.Tasks.Task Create_And_Update_WithTooLongSubject_AreRejected()
        {
            var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
            if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie!, ".OnlineContract.Auth"));

            var create = await client.PostAsJsonAsync("/api/notes", new { Subject = new string('s', 201), Comment = "c", ProductId = 100 });
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, create.StatusCode);

            var ok = await client.PostAsJsonAsync("/api/notes", new { Subject = new string('s', 200), Comment = "c", ProductId = 100 });
            var created = await ok.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>();
            Assert.True((bool)created!["success"]!);

            var update = await client.PutAsJsonAsync($"/api/notes/{(int)created["id"]!}", new { Subject = new string('s', 201) });
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, update.StatusCode);
        }

        #region Deactivating a product note (bug 14): the note changes in place and a main note stays active

        [Fact]
        public async System.Threading.Tasks.Task Deactivate_NonMainProductNote_ChangesThatNote_AndAddsNoNote()
        {
            var product = await AddProductAsync();
            var main = await AddNoteAsync(product, isMain: true);
            var note = await AddNoteAsync(product, isMain: false);
            var before = await NoteAsync(note);
            var client = await AdminAsync();

            var response = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false, Stamp = before.Stamp });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(body.GetProperty("success").GetBoolean());
            Assert.Equal(note, body.GetProperty("id").GetInt32());
            var after = await NoteAsync(note);
            Assert.False(after.IsActive);
            Assert.Equal((before.ProductId, before.Subject, before.Comment, before.IsMain, before.Stamp + 1), (after.ProductId, after.Subject, after.Comment, after.IsMain, after.Stamp));
            Assert.Equal(new[] { main, note }, await NoteIdsAsync(product));
            Assert.True((await NoteAsync(main)).IsActive);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async System.Threading.Tasks.Task Deactivate_MainProductNote_IsRefused_AndChangesNothing(bool alsoUnsetMain)
        {
            // Also refused when the same request unsets Main, so the rule cannot be bypassed in one request
            var product = await AddProductAsync();
            var main = await AddNoteAsync(product, isMain: true);
            var before = Describe(await NoteAsync(main));
            var client = await AdminAsync();

            var response = alsoUnsetMain
                ? await client.PutAsJsonAsync($"/api/notes/{main}", new { IsActive = false, IsMain = false })
                : await client.PutAsJsonAsync($"/api/notes/{main}", new { IsActive = false });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Equal(NotesController.MainNoteCannotBeDeactivatedMessage, body.GetProperty("message").GetString());
            Assert.Equal(before, Describe(await NoteAsync(main)));
            Assert.Equal(new[] { main }, await NoteIdsAsync(product));
        }

        [Fact]
        public async System.Threading.Tasks.Task Deactivate_AnAlreadyInactiveNote_SucceedsAgain_AndAddsNoNote()
        {
            var product = await AddProductAsync();
            var note = await AddNoteAsync(product, isMain: false, isActive: false);
            var client = await AdminAsync();

            for (var attempt = 0; attempt < 2; attempt++)
            {
                var response = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false, Stamp = (await NoteAsync(note)).Stamp });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
            }

            Assert.False((await NoteAsync(note)).IsActive);
            Assert.Equal(new[] { note }, await NoteIdsAsync(product));
        }

        [Fact]
        public async System.Threading.Tasks.Task Deactivate_AMissingNote_IsNotFound_AndAddsNoNote()
        {
            var product = await AddProductAsync();
            var removed = await AddNoteAsync(product, isMain: false, isDeleted: true);
            var before = Describe(await NoteAsync(removed));
            var client = await AdminAsync();

            foreach (var id in new[] { removed, 0, int.MaxValue })
                Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/notes/{id}", new { IsActive = false })).StatusCode);

            Assert.Equal(before, Describe(await NoteAsync(removed)));
            Assert.Equal(new[] { removed }, await NoteIdsAsync(product));
        }

        [Theory]
        [InlineData("null")]
        [InlineData("{\"IsActive\":\"no\"}")]
        [InlineData("not json")]
        public async System.Threading.Tasks.Task Deactivate_AnInvalidRequest_IsRejected_AndChangesNothing(string json)
        {
            var product = await AddProductAsync();
            var note = await AddNoteAsync(product, isMain: false);
            var before = Describe(await NoteAsync(note));
            var client = await AdminAsync();

            var response = await client.PutAsync($"/api/notes/{note}", new StringContent(json, Encoding.UTF8, "application/json"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(before, Describe(await NoteAsync(note)));
            Assert.Equal(new[] { note }, await NoteIdsAsync(product));
        }

        [Fact]
        public async System.Threading.Tasks.Task Deactivate_WithoutAStaffRole_IsRefused_AndChangesNothing()
        {
            var product = await AddProductAsync();
            var note = await AddNoteAsync(product, isMain: false);
            var main = await AddNoteAsync(product, isMain: true);
            var before = new[] { Describe(await NoteAsync(note)), Describe(await NoteAsync(main)) };
            var customer = await TestUsers.CreateAndLoginAsync(_factory, (int)UserRole.Customer);
            var unknownRole = await TestUsers.CreateAndLoginAsync(_factory, 3);
            var anonymous = _factory.CreateClientNoRedirect();

            foreach (var (client, expected) in new[] { (customer, HttpStatusCode.Forbidden), (unknownRole, HttpStatusCode.Forbidden), (anonymous, HttpStatusCode.Unauthorized) })
            {
                Assert.Equal(expected, (await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false })).StatusCode);
                Assert.Equal(expected, (await client.PutAsJsonAsync($"/api/notes/{main}", new { IsActive = false, IsMain = false })).StatusCode);
                // The other endpoints that change product notes
                Assert.Equal(expected, (await client.PutAsJsonAsync($"/api/products/{product}/notes", new { Update = new[] { new { Id = note, IsActive = false, Stamp = 0 } }, SetMainId = note, SetMainStamp = 0 })).StatusCode);
                Assert.Equal(expected, (await client.PutAsJsonAsync($"/api/products/{product}/details", new { Stamp = 0, Notes = new { SetMainId = note, SetMainStamp = 0 } })).StatusCode);
            }

            Assert.Equal(before, new[] { Describe(await NoteAsync(note)), Describe(await NoteAsync(main)) });
            Assert.Equal(new[] { note, main }, await NoteIdsAsync(product));
        }

        [Fact]
        public async System.Threading.Tasks.Task Deactivate_WithAStaleStamp_IsRefused_AndKeepsTheNewerChange()
        {
            var product = await AddProductAsync();
            var note = await AddNoteAsync(product, isMain: false);
            var client = await AdminAsync();
            var loadedStamp = (await NoteAsync(note)).Stamp;
            // Someone else changes the note after it was loaded
            var newerChange = await client.PutAsJsonAsync($"/api/notes/{note}", new { Comment = "newer comment", Stamp = loadedStamp });
            Assert.True((await newerChange.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
            var newer = Describe(await NoteAsync(note));

            var response = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false, Stamp = loadedStamp });

            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Contains("another user has changed it", body.GetProperty("message").GetString());
            Assert.Equal(newer, Describe(await NoteAsync(note)));
            Assert.Equal(new[] { note }, await NoteIdsAsync(product));
        }

        [Fact]
        public async System.Threading.Tasks.Task Deactivate_AProductNoteWithoutItsStamp_IsRefused_ButAContractNoteNeedsNone()
        {
            // The Product and Notes pages send the stamp they loaded; the contract page edits contract notes without one
            var product = await AddProductAsync();
            var note = await AddNoteAsync(product, isMain: false);
            var before = Describe(await NoteAsync(note));
            var contractNote = await AddContractNoteAsync(await AddContractAsync());
            var client = await AdminAsync();

            var response = await client.PutAsJsonAsync($"/api/notes/{note}", new { IsActive = false });
            var contractResponse = await client.PutAsJsonAsync($"/api/notes/{contractNote}", new { IsActive = false });

            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Contains("another user has changed it", body.GetProperty("message").GetString());
            Assert.Equal(before, Describe(await NoteAsync(note)));
            Assert.Equal(new[] { note }, await NoteIdsAsync(product));
            Assert.True((await contractResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
            Assert.False((await NoteAsync(contractNote)).IsActive);
        }

        [Fact]
        public async System.Threading.Tasks.Task MainProductNote_LinkedToAContract_CannotBeDeactivatedThroughTheContractNotes()
        {
            var product = await AddProductAsync();
            var main = await AddNoteAsync(product, isMain: true);
            var contract = await AddContractAsync();
            var client = await AdminAsync();
            // PUT /api/notes/{id} can no longer give a product note a contract; a note saved with both before is reached here too
            await LinkToContractAsync(main, contract);
            var before = await NoteAsync(main);
            Assert.Equal((product, contract), (before.ProductId, before.ContractId));

            var response = await client.PutAsJsonAsync($"/api/contracts/{contract}/notes", new { Update = new[] { new { Id = main, IsActive = false, Stamp = before.Stamp } } });

            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Equal(NotesController.MainNoteCannotBeDeactivatedMessage, body.GetProperty("message").GetString());
            Assert.Equal(Describe(before), Describe(await NoteAsync(main)));
        }

        private async System.Threading.Tasks.Task<int> AddContractAsync()
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var contract = new Contract { InputUserId = 123, ContractState = ContractState.Submitted, EntryDate = DateTime.Now, Amount = 100m, AmtMatched = 0m, IsActive = true, IsDeleted = false, Stamp = 0 };
            db.Contracts.Add(contract);
            await db.SaveChangesAsync();
            return contract.Id;
        }

        private async System.Threading.Tasks.Task<int> AddContractNoteAsync(int contractId)
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var note = new Note
            {
                ContractId = contractId, Subject = "Contract subject", Comment = "Contract comment", IsActive = true, InputDt = DateTime.Now,
                InputUserId = 124, LastModifiedById = 124, LastUpdatedDt = DateTime.Now, Stamp = 0
            };
            db.Notes.Add(note);
            await db.SaveChangesAsync();
            return note.Id;
        }

        private async System.Threading.Tasks.Task LinkToContractAsync(int noteId, int contractId)
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Notes.SingleAsync(n => n.Id == noteId)).ContractId = contractId;
            await db.SaveChangesAsync();
        }

        private async System.Threading.Tasks.Task<HttpClient> AdminAsync()
        {
            var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
            if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie);
            return client;
        }

        // Each test uses its own active product: the seeded product is activated and deactivated by other tests
        private async System.Threading.Tasks.Task<int> AddProductAsync()
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var product = new Product { Name = "Notes " + Guid.NewGuid().ToString("N")[..8], IsActive = true, IsDeleted = false, InputDt = DateTime.Now, Stamp = 0 };
            db.Products.Add(product);
            await db.SaveChangesAsync();
            return product.Id;
        }

        private async System.Threading.Tasks.Task<int> AddNoteAsync(int productId, bool isMain, bool isActive = true, bool isDeleted = false)
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var note = new Note
            {
                ProductId = productId, Subject = isMain ? "Main subject" : "Other subject", Comment = isMain ? "Main comment" : "Other comment",
                IsMain = isMain, IsActive = isActive, IsDeleted = isDeleted, InputDt = DateTime.Now, InputUserId = 124, LastModifiedById = 124,
                LastUpdatedDt = DateTime.Now, Stamp = 0
            };
            db.Notes.Add(note);
            await db.SaveChangesAsync();
            return note.Id;
        }

        private async System.Threading.Tasks.Task<Note> NoteAsync(int id)
        {
            using var scope = _factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notes.AsNoTracking().SingleAsync(n => n.Id == id);
        }

        // Every note row of the product, removed ones included: a second (duplicate) note would show up here
        private async System.Threading.Tasks.Task<int[]> NoteIdsAsync(int productId)
        {
            using var scope = _factory.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().Notes.AsNoTracking()
                .Where(n => n.ProductId == productId).OrderBy(n => n.Id).Select(n => n.Id).ToArrayAsync();
        }

        private static string Describe(Note n) =>
            $"{n.Id}|{n.ProductId}|{n.ContractId}|{n.Subject}|{n.Comment}|{n.IsMain}|{n.IsActive}|{n.IsDeleted}|{n.Stamp}|{n.LastModifiedById}|{n.LastUpdatedDt:o}";

        #endregion

        private static string ExtractCookie(string setCookieHeader, string cookieName)
        {
            var parts = setCookieHeader.Split(';');
            var nv = parts[0];
            if (nv.StartsWith(cookieName + "=")) return nv;
            return nv;
        }
    }
}