namespace Caligo.Api.Dtos;

public record PersonDto(string Id, string UserName, string? Email, string Role);

public record PeoplePageDto(IReadOnlyList<PersonDto> Items, int Total, int Page, int PageSize);

public record SetRoleRequest(string? Role);
