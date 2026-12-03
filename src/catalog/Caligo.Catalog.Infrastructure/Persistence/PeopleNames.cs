using Microsoft.EntityFrameworkCore;
using Caligo.Catalog.Application.Abstractions;

namespace Caligo.Catalog.Infrastructure.Persistence
{
    public class PeopleNames : IPeopleNames
    {
        private readonly StreamingDbContext _db;

        public PeopleNames(StreamingDbContext db)
        {
            _db = db;
        }

        public async Task<IReadOnlyDictionary<string, string>> ByIdentityAsync(
            IReadOnlyCollection<string> identityIds, CancellationToken cancellationToken = default)
        {
            if (identityIds.Count == 0)
            {
                return new Dictionary<string, string>();
            }

            var people = await (
                from link in _db.BlogUsers.AsNoTracking()
                join user in _db.Users.AsNoTracking() on link.UserId equals user.UserId
                where identityIds.Contains(link.IdentityId)
                select new { link.IdentityId, user.FirstName, user.LastName }).ToListAsync(cancellationToken);

            return people
                .Select(person => (person.IdentityId, Name: ContentRows.FullName(person.FirstName, person.LastName)))
                .Where(person => person.Name.Length > 0)
                .GroupBy(person => person.IdentityId)
                .ToDictionary(group => group.Key, group => group.First().Name);
        }
    }
}
