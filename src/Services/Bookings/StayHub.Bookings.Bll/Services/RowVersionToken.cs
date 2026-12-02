using StayHub.Bookings.Domain.Exceptions;

namespace StayHub.Bookings.Bll.Services;

/// <summary>Перетворення токена конкурентності (base64 ROWVERSION) з HTTP у byte[8].</summary>
internal static class RowVersionToken
{
    public static byte[]? Parse(string? token, string field = "RowVersion")
    {
        if (string.IsNullOrWhiteSpace(token)) return null;

        // If-Match може прийти в лапках (ETag): "AAAAAAAAB9I="
        var value = token.Trim().Trim('"');
        if (value.StartsWith("W/", StringComparison.Ordinal)) value = value[2..].Trim('"');

        try
        {
            var bytes = Convert.FromBase64String(value);
            if (bytes.Length == 8) return bytes;
        }
        catch (FormatException)
        {
            // нижче — єдине повідомлення для будь-якого некоректного значення
        }

        throw new ValidationException(field, "RowVersion must be the base64 value returned by the API");
    }
}
