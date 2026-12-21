using System;
using System.IO;
using System.Security.Cryptography;

namespace Tarsnezet.Preview;

internal sealed class LocalPairing
{
    private readonly string pairFile;
    private string? code;
    private DateTime expiration;
    private int attempts;

    public LocalPairing(string dataDirectory)
    {
        Directory.CreateDirectory(dataDirectory);
        pairFile = Path.Combine(dataDirectory, "paired");
    }

    public bool IsPaired => File.Exists(pairFile);
    public string? CurrentCode => DateTime.UtcNow < expiration ? code : null;

    public string IssueCode()
    {
        using var random = RandomNumberGenerator.Create();
        var bytes = new byte[4];
        uint value;
        do
        {
            random.GetBytes(bytes);
            value = BitConverter.ToUInt32(bytes, 0);
        } while (value >= 4_294_000_000u);

        code = (value % 1_000_000).ToString("D6");
        attempts = 5;
        expiration = DateTime.UtcNow.AddMinutes(3);
        return code;
    }

    public bool TryUseCode(string input)
    {
        if (CurrentCode is null)
            return false;
        if (input == code)
        {
            code = null;
            return true;
        }

        if (--attempts == 0)
            code = null;
        return false;
    }

    public void MarkPaired()
    {
        using var marker = new FileStream(pairFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        code = null;
    }

    public void Forget()
    {
        File.Delete(pairFile);
        code = null;
    }
}
