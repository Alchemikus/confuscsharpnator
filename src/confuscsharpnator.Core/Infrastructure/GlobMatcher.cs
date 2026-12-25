using System.Text;
using System.Text.RegularExpressions;

namespace confuscsharpnator.Core.Infrastructure
{
    /// <summary>
    /// Evaluates relative file paths against glob patterns supporting <c>*</c>, <c>**</c>, and <c>?</c> wildcards.
    /// </summary>
    public class GlobMatcher
    {
        /// <summary>
        /// Determines whether the specified relative path matches the given glob pattern.
        /// </summary>
        /// <param name="relativePath">The normalized relative file path using forward slashes (<c>/</c>).</param>
        /// <param name="pattern">The glob pattern (supporting wildcards such as <c>*</c>, <c>**</c>, and <c>?</c>).</param>
        /// <returns><see langword="true"/> if <paramref name="relativePath"/> matches <paramref name="pattern"/>; otherwise, <see langword="false"/>.</returns>
        public bool IsMatch(string relativePath, string pattern)
        {
            if (string.IsNullOrWhiteSpace(relativePath) || string.IsNullOrWhiteSpace(pattern))
            {
                return false;
            }

            string normalizedPath = relativePath.Replace('\\', '/');
            Regex matcher = GlobToRegex(pattern);
            return matcher.IsMatch(normalizedPath);
        }

        private static Regex GlobToRegex(string pattern)
        {
            var regexBuilder = new StringBuilder("^");
            int i = 0;

            while (i < pattern.Length)
            {
                if (pattern[i] == '*')
                {
                    bool isDoubleStar = i + 1 < pattern.Length && pattern[i + 1] == '*';
                    if (isDoubleStar)
                    {
                        bool hasTrailingSlash = i + 2 < pattern.Length && pattern[i + 2] == '/';
                        if (hasTrailingSlash)
                        {
                            regexBuilder.Append("(?:.*/)?");
                            i += 3;
                        }
                        else
                        {
                            regexBuilder.Append(".*");
                            i += 2;
                        }
                    }
                    else
                    {
                        regexBuilder.Append("[^/]*");
                        i++;
                    }
                }
                else if (pattern[i] == '?')
                {
                    regexBuilder.Append("[^/]");
                    i++;
                }
                else
                {
                    regexBuilder.Append(Regex.Escape(pattern[i].ToString()));
                    i++;
                }
            }

            regexBuilder.Append('$');

            RegexOptions options = OperatingSystem.IsWindows()
                ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
                : RegexOptions.CultureInvariant;

            return new Regex(regexBuilder.ToString(), options);
        }
    }
}
