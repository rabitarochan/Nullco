using System.Data.Common;
using System.Linq;
using Nullco.Abstractions;
using Nullco.IntegrationTests.Sample.Extensions;

namespace Nullco.IntegrationTests.Sample
{
    public enum TicketStatus { Open = 1, Closed = 2 }

    public sealed record Ticket(long Id, string Title, long OwnerId, TicketStatus Status);

    public sealed record TicketFilter(string? Title = null, TicketStatus? Status = null, IReadOnlyList<long>? Ids = null);

    public sealed class CurrentUser(long id)
    {
        private readonly long _id = id;

        public int Reads { get; private set; }

        public long Id
        {
            get
            {
                Reads++;
                return _id;
            }
        }
    }

    /// <summary>SQL の中の C# の式 (<c>@(…)</c> と <c>{{if …}}</c>) を実際の DB で動かすための repository。</summary>
    [NullcoDialect("Sqlite")]
    public partial class ExpressionRepository(DbConnection connection, CurrentUser currentUser)
    {
        private const string Table = "tickets";
        private readonly DbConnection _connection = connection;
        private readonly string _prefix = "a";

        [NullcoQuery("SELECT id, title, owner_id, status FROM tickets WHERE owner_id = @(currentUser.Id) ORDER BY id")]
        public partial List<Ticket> FindMine();

        [NullcoQuery("SELECT id, title, owner_id, status FROM tickets WHERE owner_id = @(currentUser.Id) OR id = @(currentUser.Id) ORDER BY id")]
        public partial Task<List<Ticket>> FindMineOrSameIdAsync(CancellationToken cancellationToken = default);

        [NullcoQuery("""
            SELECT id, title, owner_id, status FROM tickets
            WHERE title LIKE @(_prefix + "%") AND status = @(TicketStatus.Open) AND id <= @(Math.Max(limit, 1))
            ORDER BY id
            """)]
        public partial List<Ticket> FindOpenWithPrefix(int limit);

        [NullcoQuery($"SELECT id, title, owner_id, status FROM {Table} WHERE title = @(title.Unquote())")]
        public partial Ticket? FindByQuotedTitle(string title);

        [NullcoQuery("SELECT id, title, owner_id, status FROM tickets WHERE id IN (@(tickets.Select(t => t.Id).Distinct())) ORDER BY id")]
        public partial List<Ticket> Reload(IEnumerable<Ticket> tickets);

        [NullcoQuery("""
            SELECT id, title, owner_id, status FROM tickets WHERE 1 = 1
            {{if !string.IsNullOrEmpty(filter?.Title)}} AND title = @(filter.Title.Trim()) {{/if}}
            {{if filter?.Status is not null}} AND status = @(filter.Status) {{else}} AND status <> @(TicketStatus.Closed) {{/if}}
            {{if filter?.Ids is { Count: > 0 }}} AND id IN (@(filter.Ids)) {{/if}}
            ORDER BY id
            """)]
        public partial List<Ticket> Search(TicketFilter? filter);

        [NullcoQuery("SELECT id, title, owner_id, status FROM tickets WHERE 1 = 1 {{if onlyMine}} AND owner_id = @(currentUser.Id) {{/if}} ORDER BY id")]
        public partial Page<Ticket> FindPage(bool onlyMine, int pageSize, int pageIndex);

        [NullcoQuery("SELECT id, title, owner_id, status FROM tickets WHERE 1 = 1 {{if ids != null}} AND id IN (@ids) {{/if}} ORDER BY {@order}")]
        public partial List<Ticket> FindByIds(IReadOnlyList<long>? ids, string order);

        [NullcoQuery("SELECT COUNT(*) FROM tickets WHERE owner_id = @(currentUser.Id)")]
        public partial int CountMine();
    }
}

namespace Nullco.IntegrationTests.Sample.Extensions
{
    public static class TitleExtensions
    {
        public static string Unquote(this string text) => text.Trim('"');
    }
}
