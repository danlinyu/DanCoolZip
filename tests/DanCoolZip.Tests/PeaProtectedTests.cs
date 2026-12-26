using System.Security.Cryptography;
using DanCoolZip.Core;
using Xunit;

namespace DanCoolZip.Tests;

public sealed class PeaProtectedTests
{
    // PeaZip 11.5.0, PCOMPRESS0, SHA-256 member and volume checksums.
    // The test data and its disposable password are public.
    [Theory]
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAAMBMAAJ/IstR+XWxfDHIBP9rZbG0jsxvfjobjLoKEcjJbw0y/WnQyjDy2ogV+A0T3hkvBJcOyXolJqtWY/HSA6bFa1hINOliph2XiqLhhnNAMcA2UTmqO4yPk4Awxcgp5i1caxdVFTdonRFQkdOfqH656KFw9H34P8mN31j7NR9EN3ORU1AMiHgBPZ7rOIfYBPWsBV0IfzxzpXp6mevE=")] // HMAC
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAAMRMAAIkQXkWnIfTb/X1xzdXeBPrS4hVOWEO/edPG7enAV+R6ZAWPB9r9wyls8eTsEcHvnlISrlkYsAJNu0Vvl+GeZ3Zvh4Whz6SgrchlSqGlRZAK/SGDI/YitlFCp0axocuMhsZ60/xAtnSPYGOJt7im21q1ya9zjuEqzOp7BB6ttyvcXbJ6FlOoxGACEA7jeb1pqPj3sb4/vSscMvA=")] // EAX
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAAMhMAACFDBZXVBAfm4CKr4x2FuUpqiIXoU7nG2U3tWW0W1m6B3Ut2IjRYayBtPK5iWLrJ/NFtlhGn0GEz3Ob7T3qE4stbBNCJvADMZ3uJKbKHO8+KlEPMEhQzBRN7d2XZwhfKmvKtlEixOgp9LpVMg91q509iurKBSMHw4VgCG+vgj5nUwgT9lnGsqfRUmXgi6zlueAKT2wQ/b8H4rME=")] // TF
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAAMxMAAI/o3YHMsHWf1uXKEvS0rH4O1Fr9oAeDbIBmfLmhqIwo8wp+CwEPR2kinN0EHH9kPnPk/Pyuz8CyHw1T/dG2qO53S5YCvvOb233D11Zi/X5DM8ZSIf1KRYKub0PEuJ1G8wAAazySzehwRmAeL4QLhyr1Cr2M46S6x+kddGzTn+9E3I1RSjkFYvRPAJcZVr5Uwhvl2kb95pCV0+A=")] // SP
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAAQRMAAADvfXzpyj1L+Bz/dbrJv+cHFZsisPgCqz9QlrcnXFq0SYvJn+Ktut5cA+x25abpUQF65knrgF2NAKlGbBE0CtR4z852cZtjRfsPyA5v2Snis72cA5tJFu0qec47hGZwCTYGoM0RHO2C4oskdXB/7rLYVbJ2ghFr36+uy1eaFNmO5n2gfkurIPpTQS5sPEwrFMx7jj8mC45icxs=")] // EAX256
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAAQhMAAOSR3aFovOGNzqMB4pRJ5FRxe8EP1ZpJKum4NFynlyqQ62XM1+02suZdy73nOjodkxe2OdhyMbiRCkD3ADIbiWZSyYUvf+7C7UxtzBWJFs2GMbRZMT/uTvOgzVJPsqPa8Y8mstxhquIqK6vkYzr1iiVkUvzGfo1Ca1EHxULVkwWeG7kfbLeXSR1OLpJLc5ERc1Plie+wuLZHQRg=")] // TF256
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAAQxMAAFt3gHKB/h3kC8xLxihDfgGRsWuDizBx6s6xCWrRS+8B229HIn+dCQzqI5LXgoucQTGliQho6r+hDXeD3KXEpSBRvlVMvAwzq70S08pcX/e9d12gkGKkZI6blWtRp0l+p+IbNzMHyG5DewNiijcwia49qki/PZYFqb+8PoJoBmWDxI69hC3cmnhMCc27NLhfBg/Yd3hk6jZyu9o=")] // SP256
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAARBMAAHr1+dOOiSWiF/HE4gAAAAACybtQ0FTmdgKxZfAAAAAANATVpkMivGQr7fF7+SyzZhq4+z2oTTeXAB0pAYanG1fA0acFsRY1/hoDRW2R0vcsM8Y+kIcAd5BGJbvojBn+8XQ98k9qsXds+kGtICY2s3ZucWDahwGdb2GyqwDh0gjIUwgVjVkRo7Z4jLh9TPEMZVR+GMMCNb2uhi70KCImIJharf5pW4DgjjKy2WQWD4ztR8A7OxLIketqfbdbcLVAZFI4pfRtMKBobJOhW3s5oMSOisiB7imPwwcdfNoqfXk/6C0TrS3N/QL/q6sFx+oaDxlA1gOVx5QTqSRaq0ernT8MK+lrQqnbpr0mGtbmpZtPO5N7WA==")] // TRIATS
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAARRMAAOfs9VLzGGRN16Vd2wAAAABIJhLtb5Ucg7Zf+JoAAAAAf/ILWE2wAdDD1QgUn9QeLNIgYK1kKY1UzJE2qkWr9WZeyXFzdxE/JM1qHcgbBqIQQucapIYVz8ZfCScBff0OmrbkdPN1mfcFCntTi39nokvG0akf8yt62QmeD5T06r+BXDGC6EIz0HvGGz0UCzRksQM4hJstm5fLZ2c4WwdqGtFsZ9/M/s8OMYWNZfdOB+D9EFcrjT+5+nxuw1H5zU6MOb1w24AXa5QlF3lPKtd6OTgpdNPpUhHfPChsw4QOSkUKmk4KCB51Aagvg/vJELI9bBQ9LcfawLzHjIoptpy1K+F6RIvCpma6wuTVg3herAFXbHI7PSD7pdqMeoiNQic00Osgijs0zqU3XqsSxHyvYEBk76I=")] // TRITSA
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAARhMAAB1utgsfNy0Dby2AwwAAAAD7cMaHTEvKHZ5NTa4AAAAA+5xxnZ/KIgkVU2pleExOe9m3CR7Zmr8+CfI88sc+RBcbw587tTFybX1ccxEpXcIZrj64EgDITNtolGAyk2ucGZW9gU7BORG8lY0X2atO35dykUFxkFwt3KaQUeKkqxGETaON89OqjSAe7PVL6j8NVEeR81ecUiLxpnaJBE2KyCYjLDz9SnisAOwVvHuBdrHiMsGEl54SXX+g+PvaGqGbDZtxiOR15ekjwivmfv84YhA+E8MoEHt7OrRXB6nlJAmVpInB")] // TRISAT
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAARxMAAONyKbdwP66k7rpDfQAAAAA816wdv8uBWq+uDkMAAAAAjTUaC9KYpqBUUKfLEvFuly5IP3obPL/Uh4NANAn5z1aJFWPQLN3NuW07Rqm/LrksIaSyHChYOoSBSCl5ytq4hIReE8d4d6wESFBMXzcbvJDnarR2Us8pcTe81DgVU03neFczMVSJSf/kCy7aMWl4XKJyfaF6QvA7jKwTMupKvCrerNGEvRiNW/jcrz7N61lr/1HFGqCjbHZBtrJshdh+gmMWdcya2vrRGF2Q0jh/lO6MrZS2sYyAaxI4Np5BuCyO8WAtBkwVvXo3ditpESkaW76Q1SFksjBRTMvQN67Fvw==")] // SRIATS
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAASBMAAM1oYJNgksumS8sPGwAAAAC9UpGyN6xbDzohIcsAAAAAX0iTmn+cJVb+v5byWH3noW40GLMsrZwJZK/GmijPG4PpwKnEFLwcLvVmeIj2m++4eCvuwBtq4LBvyqA80ducsWi8DPUUfQlB7lbRu3PxXi2aZydzjHfhgwWaQW1d2su2GIljhWkvXaKkDeB7q/auv/x8aIHmVrCn28qu02FJT7XnQkVbsHFECgputYqJSdEKjIGNJs10+bprTiulbv6IDrtDNLguYetWDxxttu7jAtz1pQgeqQ2H1IJvl4s3Y4IefuTvva5ESt3H8qnf/Cjb2MKcI0gngV3GlWcQC+qdJPUXPEGpCInHJPy6VDf1VfJQXxnx6BN9TQtPiKwxXx0z1SBwb/gMQS5DavpYLmKY6fSSbCaAhJ8w30FUZpmYP5IR")] // SRITSA
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAASRMAANgycnzq/dwH+XCU7AAAAAA3t/lD7ZQCpAPboe4AAAAA3QjHJnfWd0zhbapr9QXcpjOI7jJRIUb3FHkrX261ys7TikmPrwhyms1Wn5XR/9296AUf8JNWhC0/e3eZNde8LxAQVGVhWhuphDKcmPqCHCziTZGqwtHb9h5vlH4T8uj4g3Cls5dmO1Y9RUJ5WnR5fmxiQdxTZ1NY9/WZhSSLjTG5o2LBxDwsI3Tx1ib3G1BKLfixZ15l+pHSplJMRt1bC/6wG+cBVUOmWj1j61fVFP8/m62WJY/y2TfxOCD9/LeNbnfQEWVrpE2G9ldgPcL61cRyzVwr8wwzRy1O3BRNFYpa7sNXltQdMDm3yQjGrj7spS+QDrI5WVP6s5iwVtETwPeJGWjpDNaPlRDXJap1ZoUXD8BLQpwGYUUf16nylFBAqwvnAXxgDFTl0XE=")] // SRISAT
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAAShMAAOnscuCJNK9m6aPV0gAAAACDRisE2p9Cc8sxc/sAAAAAIxVqBH5eoukKalYABqqVlq/WJeRMIMHDZlyBC2Uxg/exxAMIaQmQW7blwUXBmwZRPTXQpiBPriy0ugAKlTuZjUSZTgtispArWjkVd1Bc6ZULVf4XPY07XHpUmfUKsUkcfboVVcDOADdm/AJkQSVqCgPtzFUnNJBAXNb0vTWglWRGEVq5z9iKLHeNLiKqPy+yWp5gooASn4C3E5ZC9XVkq+A/uKS+/JKc+oXdBYIE6nnQNavxJ5lTgdP09zIYpyfHz3VcRw+B/9kR0hl97oeaeUV4jMHtZB30DM55mg9j+YVd68gNt1vmjPyjY/cZjXzIFlZBP8UvtcEQiBxr2lTJE1hg7GqrwPfCPuQpTd733DYkks3y0vFpq9X/hDZj5uFW")] // HRIATS
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAASxMAAAs5ElApR5BYlfy/9gAAAABsunZRQTKsg1BV7FQAAAAAwCVW8Z8+hb3Z9TEjiwDNTQQMZeExMUFm0O8XgZ3bdDECjEV7eUV/ux5VtA+kAs6fTqKje1sqrYQeM0TkYQcUN48x6jx/rD33EfoWkDt+2hwb8u3rOkEw85lqHkD/mjORF8zQH3JUJLXFkHwmMukleaxCnjqYyc3wfkRKw9RzAwMOsUwBHwcHGsqjN0Dadmt5IubfTrZO6X4t/uQ9yAiMluz0kJ5M5uhnolza4CZKHCNlMWJ1cTqWqqDal4KQpVfmHXKMahyQZQRo+lKlXJAw+EFhb9JlQMs9qG50EHVkQtE0DjcV3X0FnpQn1I9k1fw=")] // HRITSA
    [InlineData("6gEGEwAzMAEhAAAAUE9EAAAATBMAAGXxUls06Z3NGx7LDgAAAABIQbJXBVXrTiTLhB8AAAAAyEqyRu29NrlYojq3sHBcqFQ8CpAuZd8S788bNqar5Y55JWC3r98Fd67qkbZf65W7ck+0VYEhpYlDrudzLc/VcoIX8msmZO2iJ8H6QrNF8Qq3DAQ7hU4jQ7sU+Nc9VRY8UshXZm2kQR2MXYv1PoaPudsl7IoloMMftKdA2Syv/SJys0XYsibJXaUBhNsVOGOkdw62LQLUPdsyG96QN4mcc8jNiWypZSYSijk9QmPkAu/t4uI1zIYs61m89w2af2WyckoVBx3mHlJDLWBzz0d3lRmpWjPIcu8NblVNu94fAZMtKt0pjbOQmKrWs1RqLKm/R8BcyRf+6hmlopXTQzn9AjR8aHdhxkTVVj8EEpOz1YyNG9uywhY13qY=")] // HRISAT
    public void ReadsAuthenticatedPeaAndRejectsModifiedData(string sample)
    {
        const string password = "disposable-test-password";
        byte[] data = Convert.FromBase64String(sample);
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".pea");
        try
        {
            File.WriteAllBytes(path, data);
            Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(path));
            Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(path, "wrong"));
            using (var archive = ArchiveEngine.Open(path, password))
            {
                var member = Assert.Single(archive.Items);
                Assert.True(member.Encrypted);
                Assert.Equal("known PEA test data\n"u8.ToArray(), ArchiveEngine.Preview(archive, member.Id));
            }

            // Keep the volume checksum valid so this specifically tests authentication.
            data[data[18] >= 68 ? 68 : 36] ^= 1;
            SHA256.HashData(data.AsSpan(0, data.Length - 32)).CopyTo(data, data.Length - 32);
            File.WriteAllBytes(path, data);
            var error = Assert.Throws<InvalidDataException>(() => ArchiveEngine.Open(path, password));
            Assert.Contains("authentication", error.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OpensSplitPeaWithTheOriginalKeyFile()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            // PeaZip 11.5.0, Twofish EAX, PCOMPRESS3, 128-byte volumes.
            string first = Path.Combine(folder.FullName, "sample.000001.pea");
            string last = Path.Combine(folder.FullName, "sample.000002.pea");
            string key = Path.Combine(folder.FullName, "key.bin");
            File.WriteAllBytes(first, Convert.FromBase64String("6gEGEwAzMAEhAAAAUE9EAAMAMhMAAGxvtFbN0mwj+Tm3LEOhg63pIUA8gYaKmAEIyh7wK8Q9a9++WM2ZD/PfziPm5pKwyaQSlDQFWgCb+aYdSTikF7ftYbDYOiYQELR+tICe7FPb3gWxpFrTkQxY4CzrmifaYTvkmzMrLWHJPGI="));
            File.WriteAllBytes(last, Convert.FromBase64String("17+yAFJC9P4scQFT7QHRMQSmjGWLUvUCZtxyY5xnjQwLfgpKzKM6SrzUDPFImgAoBn7ye4mzaowW6eb2QCTcQLdYZmvxjhJ8zRwBydXFSsgCBfA4dLj5ZQ182vs="));
            const string password = "disposable-test-password";
            Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(last, password));
            File.WriteAllBytes(key, [0, 1, 2]);
            Assert.Throws<PasswordRequiredException>(() => ArchiveEngine.Open(last, password, default, null, peaKeyFile: key));
            File.WriteAllBytes(key, Enumerable.Range(0, 48).Select(i => (byte)i).ToArray());
            using var archive = ArchiveEngine.Open(last, password, default, null, peaKeyFile: key);
            Assert.Equal("known PEA test data\n"u8.ToArray(), ArchiveEngine.Preview(archive, Assert.Single(archive.Items).Id));
        }
        finally { folder.Delete(true); }
    }
}
