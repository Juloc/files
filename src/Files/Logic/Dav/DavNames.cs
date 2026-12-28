using System.Text;

namespace Files.Dav;

/// <summary>
/// The one place where names are compared across their two Unicode forms (addresses, stored names, locks). macOS sends a letter with an accent as two characters (the letter and a combining mark). The app runs with invariant globalisation, where
/// <c>string.Normalize</c> does nothing, so this small fixed table composes the letters of the Latin script; anything else stays as it is.
/// </summary>
public static class DavNames
{
    /// <summary>Per combining mark: the plain letters it goes with, and the composed letter at the same position (from the Unicode character database).</summary>
    private static readonly (char Mark, string Plain, string Composed)[] Table =
    [
        ('\u0300', "AEIOUaeiouNnWwYy", "\u00c0\u00c8\u00cc\u00d2\u00d9\u00e0\u00e8\u00ec\u00f2\u00f9\u01f8\u01f9\u1e80\u1e81\u1ef2\u1ef3"),
        ('\u0301', "AEIOUYaeiouyCcLlNnRrSsZzGgKkMmPpWw", "\u00c1\u00c9\u00cd\u00d3\u00da\u00dd\u00e1\u00e9\u00ed\u00f3\u00fa\u00fd\u0106\u0107\u0139\u013a\u0143\u0144\u0154\u0155\u015a\u015b\u0179\u017a\u01f4\u01f5\u1e30\u1e31\u1e3e\u1e3f\u1e54\u1e55\u1e82\u1e83"),
        ('\u0302', "AEIOUaeiouCcGgHhJjSsWwYyZz", "\u00c2\u00ca\u00ce\u00d4\u00db\u00e2\u00ea\u00ee\u00f4\u00fb\u0108\u0109\u011c\u011d\u0124\u0125\u0134\u0135\u015c\u015d\u0174\u0175\u0176\u0177\u1e90\u1e91"),
        ('\u0303', "ANOanoIiUuVvEeYy", "\u00c3\u00d1\u00d5\u00e3\u00f1\u00f5\u0128\u0129\u0168\u0169\u1e7c\u1e7d\u1ebc\u1ebd\u1ef8\u1ef9"),
        ('\u0304', "AaEeIiOoUuYyGg", "\u0100\u0101\u0112\u0113\u012a\u012b\u014c\u014d\u016a\u016b\u0232\u0233\u1e20\u1e21"),
        ('\u0306', "AaEeGgIiOoUu", "\u0102\u0103\u0114\u0115\u011e\u011f\u012c\u012d\u014e\u014f\u016c\u016d"),
        ('\u0307', "CcEeGgIZzAaOoBbDdFfHhMmNnPpRrSsTtWwXxYy", "\u010a\u010b\u0116\u0117\u0120\u0121\u0130\u017b\u017c\u0226\u0227\u022e\u022f\u1e02\u1e03\u1e0a\u1e0b\u1e1e\u1e1f\u1e22\u1e23\u1e40\u1e41\u1e44\u1e45\u1e56\u1e57\u1e58\u1e59\u1e60\u1e61\u1e6a\u1e6b\u1e86\u1e87\u1e8a\u1e8b\u1e8e\u1e8f"),
        ('\u0308', "AEIOUaeiouyYHhWwXxt", "\u00c4\u00cb\u00cf\u00d6\u00dc\u00e4\u00eb\u00ef\u00f6\u00fc\u00ff\u0178\u1e26\u1e27\u1e84\u1e85\u1e8c\u1e8d\u1e97"),
        ('\u0309', "AaEeIiOoUuYy", "\u1ea2\u1ea3\u1eba\u1ebb\u1ec8\u1ec9\u1ece\u1ecf\u1ee6\u1ee7\u1ef6\u1ef7"),
        ('\u030a', "AaUuwy", "\u00c5\u00e5\u016e\u016f\u1e98\u1e99"),
        ('\u030b', "OoUu", "\u0150\u0151\u0170\u0171"),
        ('\u030c', "CcDdEeLlNnRrSsTtZzAaIiOoUuGgKkjHh", "\u010c\u010d\u010e\u010f\u011a\u011b\u013d\u013e\u0147\u0148\u0158\u0159\u0160\u0161\u0164\u0165\u017d\u017e\u01cd\u01ce\u01cf\u01d0\u01d1\u01d2\u01d3\u01d4\u01e6\u01e7\u01e8\u01e9\u01f0\u021e\u021f"),
        ('\u030f', "AaEeIiOoRrUu", "\u0200\u0201\u0204\u0205\u0208\u0209\u020c\u020d\u0210\u0211\u0214\u0215"),
        ('\u0311', "AaEeIiOoRrUu", "\u0202\u0203\u0206\u0207\u020a\u020b\u020e\u020f\u0212\u0213\u0216\u0217"),
        ('\u031b', "OoUu", "\u01a0\u01a1\u01af\u01b0"),
        ('\u0323', "BbDdHhKkLlMmNnRrSsTtVvWwZzAaEeIiOoUuYy", "\u1e04\u1e05\u1e0c\u1e0d\u1e24\u1e25\u1e32\u1e33\u1e36\u1e37\u1e42\u1e43\u1e46\u1e47\u1e5a\u1e5b\u1e62\u1e63\u1e6c\u1e6d\u1e7e\u1e7f\u1e88\u1e89\u1e92\u1e93\u1ea0\u1ea1\u1eb8\u1eb9\u1eca\u1ecb\u1ecc\u1ecd\u1ee4\u1ee5\u1ef4\u1ef5"),
        ('\u0324', "Uu", "\u1e72\u1e73"),
        ('\u0325', "Aa", "\u1e00\u1e01"),
        ('\u0326', "SsTt", "\u0218\u0219\u021a\u021b"),
        ('\u0327', "CcGgKkLlNnRrSsTtEeDdHh", "\u00c7\u00e7\u0122\u0123\u0136\u0137\u013b\u013c\u0145\u0146\u0156\u0157\u015e\u015f\u0162\u0163\u0228\u0229\u1e10\u1e11\u1e28\u1e29"),
        ('\u0328', "AaEeIiUuOo", "\u0104\u0105\u0118\u0119\u012e\u012f\u0172\u0173\u01ea\u01eb"),
        ('\u032d', "DdEeLlNnTtUu", "\u1e12\u1e13\u1e18\u1e19\u1e3c\u1e3d\u1e4a\u1e4b\u1e70\u1e71\u1e76\u1e77"),
        ('\u032e', "Hh", "\u1e2a\u1e2b"),
        ('\u0330', "EeIiUu", "\u1e1a\u1e1b\u1e2c\u1e2d\u1e74\u1e75"),
        ('\u0331', "BbDdKkLlNnRrTtZzh", "\u1e06\u1e07\u1e0e\u1e0f\u1e34\u1e35\u1e3a\u1e3b\u1e48\u1e49\u1e5e\u1e5f\u1e6e\u1e6f\u1e94\u1e95\u1e96")
    ];

    private static readonly Dictionary<(char Plain, char Mark), char> Pairs = Table.SelectMany(r => r.Plain.Select((p, i) => (Key: (p, r.Mark), Value: r.Composed[i]))).ToDictionary(x => x.Key, x => x.Value);

    /// <summary>The name with every letter and mark of the table as one character.</summary>
    public static string Compose(string name)
    {
        if (name.All(char.IsAscii)) return name;
        var made = new StringBuilder(name.Length);
        foreach (var c in name)
            if (made.Length > 0 && Pairs.TryGetValue((made[^1], c), out var one)) made[^1] = one;
            else made.Append(c);
        return made.ToString();
    }
}
