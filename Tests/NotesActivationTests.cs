using System.Linq;
using System.Net.Http.Json;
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

            // Toggle deactivate via PUT
            var updResp = await client.PutAsJsonAsync($"/api/notes/{id}", new { IsActive = false });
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

        private static string ExtractCookie(string setCookieHeader, string cookieName)
        {
            var parts = setCookieHeader.Split(';');
            var nv = parts[0];
            if (nv.StartsWith(cookieName + "=")) return nv;
            return nv;
        }
    }
}