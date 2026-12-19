using System.Security.Cryptography;
using System.Text;

namespace Identity.Application.Auth;

internal static class TokenHash
{
    public static string Compute(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
