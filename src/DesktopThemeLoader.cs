using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Xml.Linq;

namespace FullscreenEditMetadata
{
    /// <summary>
    /// Holds the dictionaries loaded so far while the theme is being built; referenced from rewritten theme XAML via x:Static.
    /// </summary>
    public static class ThemeChain
    {
        public static ResourceDictionary Current { get; set; }
    }

    /// <summary>
    /// Loads the desktop theme into a standalone ResourceDictionary, so desktop windows
    /// can be styled without replacing the (fullscreen) application-wide resources.
    /// </summary>
    public static class DesktopThemeLoader
    {
        private const string XamlNs = "http://schemas.microsoft.com/winfx/2006/xaml";
        private static readonly Regex themeFileRegex = new Regex(@"\{(?:\w+:)?ThemeFile\s+'?([^'}]*?)'?\s*\}", RegexOptions.Compiled);

        /// <summary>
        /// Theme file list in the order the desktop app merges them (read from its compiled App.xaml).
        /// </summary>
        public static List<string> GetThemeFiles(string desktopExePath)
        {
            var text = Encoding.UTF8.GetString(File.ReadAllBytes(desktopExePath));
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match m in Regex.Matches(text, @"Themes/Desktop/Default/([A-Za-z0-9_/\.\-]+\.xaml)"))
            {
                var rel = m.Groups[1].Value.Replace('/', '\\');
                if (seen.Add(rel))
                {
                    result.Add(rel);
                }
            }

            return result;
        }

        /// <summary>
        /// GlobalResources.xaml points fonts at "/Fonts/..." inside the running exe. Loaded from disk that path
        /// resolves to nothing, so use the running app's own font resources (the fullscreen exe embeds the same icofont).
        /// </summary>
        private static void FixFontPaths(ResourceDictionary dict)
        {
            if (dict == null || Application.Current == null)
            {
                return;
            }

            var keys = new List<object>();
            foreach (var key in dict.Keys)
            {
                if (dict[key] is System.Windows.Media.FontFamily)
                {
                    keys.Add(key);
                }
            }

            foreach (var key in keys)
            {
                var appFont = Application.Current.TryFindResource(key) as System.Windows.Media.FontFamily;
                if (appFont != null)
                {
                    dict[key] = appFont;
                }
                else
                {
                    dict.Remove(key);
                }
            }
        }

        /// <summary>
        /// Every file is loaded from the default theme and then, if present, from the custom theme
        /// (same order as ThemeManager.ApplyTheme). Each loaded dictionary gets everything loaded before it
        /// as its first merged dictionary, so later files win and StaticResource references can see
        /// earlier files while parsing, as they would through the app resources in desktop mode.
        /// </summary>
        public static ResourceDictionary Build(string globalsFile, string defaultDir, string customDir, IList<string> files, Action<string, Exception> onError)
        {
            ResourceDictionary chain = null;
            try
            {
                // Desktop app's global resources (converters etc.), normally added by Playnite at runtime.
                if (!string.IsNullOrEmpty(globalsFile) && File.Exists(globalsFile))
                {
                    try
                    {
                        chain = LoadFile(globalsFile, false, defaultDir, customDir);
                        FixFontPaths(chain);
                    }
                    catch (Exception e)
                    {
                        if (onError != null)
                        {
                            onError(globalsFile, e);
                        }
                    }
                }

                foreach (var rel in files)
                {
                    foreach (var dir in new[] { defaultDir, customDir })
                    {
                        if (string.IsNullOrEmpty(dir))
                        {
                            continue;
                        }

                        var path = Path.Combine(dir, rel);
                        if (!File.Exists(path))
                        {
                            continue;
                        }

                        try
                        {
                            ThemeChain.Current = chain;
                            var rd = LoadFile(path, chain != null, defaultDir, customDir);
                            if (rd != null)
                            {
                                chain = rd;
                            }
                        }
                        catch (Exception e)
                        {
                            if (onError != null)
                            {
                                onError(path, e);
                            }
                        }
                    }
                }
            }
            finally
            {
                ThemeChain.Current = null;
            }

            return chain ?? new ResourceDictionary();
        }

        private static ResourceDictionary LoadFile(string path, bool linkPrevious, string defaultDir, string customDir)
        {
            // XDocument.Load decodes the file the same way Playnite's own XAML loading does.
            var doc = XDocument.Load(path, LoadOptions.PreserveWhitespace);
            var text = themeFileRegex.Replace(doc.ToString(SaveOptions.DisableFormatting), m =>
            {
                var resolved = ResolveThemeFile(m.Groups[1].Value, customDir, defaultDir);
                return resolved ?? m.Value;
            });

            doc = XDocument.Parse(text, LoadOptions.PreserveWhitespace);
            var root = doc.Root;
            if (root == null || root.Name.LocalName != "ResourceDictionary")
            {
                return null;
            }

            if (linkPrevious)
            {
                var mergedName = root.Name.Namespace + "ResourceDictionary.MergedDictionaries";
                var merged = root.Element(mergedName);
                if (merged == null)
                {
                    merged = new XElement(mergedName);
                }
                else
                {
                    merged.Remove();
                }

                var asm = typeof(ThemeChain).Assembly.GetName().Name;
                merged.AddFirst(new XElement(XName.Get("Static", XamlNs),
                    new XAttribute(XNamespace.Xmlns + "fsemchain", "clr-namespace:" + typeof(ThemeChain).Namespace + ";assembly=" + asm),
                    new XAttribute("Member", "fsemchain:ThemeChain.Current")));
                root.AddFirst(merged);
            }

            var context = new ParserContext { BaseUri = new Uri(path) };
            return XamlReader.Parse(doc.ToString(SaveOptions.DisableFormatting), context) as ResourceDictionary;
        }

        private static string ResolveThemeFile(string relPath, string customDir, string defaultDir)
        {
            relPath = relPath.Trim().Replace('/', '\\');
            foreach (var dir in new[] { customDir, defaultDir })
            {
                if (string.IsNullOrEmpty(dir))
                {
                    continue;
                }

                var full = Path.Combine(dir, relPath);
                if (File.Exists(full))
                {
                    return new Uri(full).AbsoluteUri;
                }
            }

            return null;
        }
    }
}
