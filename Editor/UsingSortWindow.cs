/*
Copyright (c) 2026 Xavier Arpa López Thomas Peter ('xavierarpa')

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEditor;
using UnityEditorInternal;

namespace UsingSort
{
    public class UsingSortWindow : EditorWindow
    {
        [Serializable]
        private class SortData
        {
            public string folderGuid = "";
            public bool useMacroSort;
            public List<string> macroOrder = new List<string>();
            public List<string> order = new List<string>();
        }

        private static readonly Regex UsingDirective = new Regex(
            @"^\s*using\s+(?:static\s+)?(?:[\w]+\s*=\s*)?[\w][\w.]*\s*;\s*$",
            RegexOptions.Compiled);

        private const string PrefKey = "UsingSort_ConfigAssetPath";

        private TextAsset configAsset;
        private DefaultAsset folder;
        private SortData data = new SortData();
        private ReorderableList reorderList;
        private ReorderableList macroReorderList;
        private Vector2 scroll;
        private int scannedFiles;
        private int foundUsings;

        private string ConfigFullPath => configAsset != null
            ? Path.GetFullPath(AssetDatabase.GetAssetPath(configAsset))
            : null;

        [MenuItem("Tools/Using Sort")]
        private static void Open()
        {
            var w = GetWindow<UsingSortWindow>("Using Sort");
            w.minSize = new Vector2(400, 460);
        }

        private void OnEnable()
        {
            var savedPath = EditorPrefs.GetString(PrefKey, "");
            if (!string.IsNullOrEmpty(savedPath))
            {
                configAsset = AssetDatabase.LoadAssetAtPath<TextAsset>(savedPath);
            }
            if (configAsset != null)
            {
                LoadData();
            }
            RebuildList();
        }

        private void OnDisable()
        {
            if (configAsset != null)
            {
                SaveData();
            }
        }

        private void SetConfigAsset(TextAsset asset)
        {
            configAsset = asset;
            if (configAsset != null)
            {
                EditorPrefs.SetString(PrefKey, AssetDatabase.GetAssetPath(configAsset));
                LoadData();
                RebuildList();
            }
            else
            {
                EditorPrefs.DeleteKey(PrefKey);
                data = new SortData();
                folder = null;
                scannedFiles = 0;
                foundUsings = 0;
                RebuildList();
            }
        }

        private void LoadData()
        {
            var path = ConfigFullPath;
            if (path != null && File.Exists(path))
            {
                data = JsonUtility.FromJson<SortData>(File.ReadAllText(path)) ?? new SortData();
            }
            else
            {
                data = new SortData();
            }

            if (!string.IsNullOrEmpty(data.folderGuid))
            {
                var folderPath = AssetDatabase.GUIDToAssetPath(data.folderGuid);
                if (!string.IsNullOrEmpty(folderPath))
                {
                    folder = AssetDatabase.LoadAssetAtPath<DefaultAsset>(folderPath);
                }
            }
        }

        private void SaveData()
        {
            var path = ConfigFullPath;
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            if (folder != null)
            {
                data.folderGuid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(folder));
            }
            else
            {
                data.folderGuid = "";
            }

            File.WriteAllText(path, JsonUtility.ToJson(data, true));
        }

        private void CreateNewConfig()
        {
            var path = EditorUtility.SaveFilePanelInProject(
                "Create Using Sort Config", "sort-order", "json",
                "Choose where to save the config file");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            var newData = new SortData();
            File.WriteAllText(path, JsonUtility.ToJson(newData, true));
            AssetDatabase.Refresh();

            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);
            if (asset != null)
            {
                SetConfigAsset(asset);
            }
        }

        private static string ParseNamespace(string usingLine)
        {
            var trimmed = usingLine.Trim();
            trimmed = trimmed.Substring(6).Trim();
            if (trimmed.StartsWith("static "))
            {
                trimmed = trimmed.Substring(7).Trim();
            }
            var eqIdx = trimmed.IndexOf('=');
            if (eqIdx >= 0)
            {
                trimmed = trimmed.Substring(eqIdx + 1).Trim();
            }
            return trimmed.TrimEnd(';').Trim();
        }

        private static string ExtractMacroPrefix(string usingLine, IReadOnlyList<string> allUsings)
        {
            var ns = ParseNamespace(usingLine);
            var segments = ns.Split('.');

            for (int depth = segments.Length; depth >= 1; depth--)
            {
                var prefix = string.Join(".", segments, 0, depth);
                var prefixDot = prefix + ".";
                int count = 0;
                foreach (var other in allUsings)
                {
                    var otherNs = ParseNamespace(other);
                    if (otherNs == prefix || otherNs.StartsWith(prefixDot))
                    {
                        count++;
                        if (count >= 2) { break; }
                    }
                }
                if (count >= 2) { return prefix; }
            }

            return segments[0];
        }

        private string GetMacro(string usingLine)
        {
            return ExtractMacroPrefix(usingLine, data.order);
        }

        private void SortMacroAZ()
        {
            data.macroOrder.Sort(StringComparer.Ordinal);
            SaveData();
            RebuildList();
        }

        private void SortMacroByLength()
        {
            data.macroOrder.Sort((a, b) => a.Length.CompareTo(b.Length));
            SaveData();
            RebuildList();
        }

        private void SortList()
        {
            if (data.useMacroSort && data.macroOrder.Count > 0)
            {
                data.order.Sort((a, b) =>
                {
                    var prefA = GetMacro(a);
                    var prefB = GetMacro(b);
                    var idxA = data.macroOrder.IndexOf(prefA);
                    var idxB = data.macroOrder.IndexOf(prefB);
                    if (idxA < 0) { idxA = int.MaxValue; }
                    if (idxB < 0) { idxB = int.MaxValue; }
                    if (idxA != idxB) { return idxA.CompareTo(idxB); }
                    return string.Compare(a, b, StringComparison.Ordinal);
                });
            }
            else
            {
                data.order.Sort(StringComparer.Ordinal);
            }
            SaveData();
            RebuildList();
        }

        private void SortByLength()
        {
            if (data.useMacroSort && data.macroOrder.Count > 0)
            {
                data.order.Sort((a, b) =>
                {
                    var prefA = GetMacro(a);
                    var prefB = GetMacro(b);
                    var idxA = data.macroOrder.IndexOf(prefA);
                    var idxB = data.macroOrder.IndexOf(prefB);
                    if (idxA < 0) { idxA = int.MaxValue; }
                    if (idxB < 0) { idxB = int.MaxValue; }
                    if (idxA != idxB) { return idxA.CompareTo(idxB); }
                    return a.Length.CompareTo(b.Length);
                });
            }
            else
            {
                data.order.Sort((a, b) => a.Length.CompareTo(b.Length));
            }
            SaveData();
            RebuildList();
        }

        private void RebuildList()
        {
            reorderList = new ReorderableList(data.order, typeof(string), true, true, false, true)
            {
                drawHeaderCallback = rect =>
                {
                    EditorGUI.LabelField(rect, $"Usings ({data.order.Count})  —  Drag to reorder");
                },
                drawElementCallback = (rect, index, active, focused) =>
                {
                    if (index >= 0 && index < data.order.Count)
                    {
                        EditorGUI.LabelField(rect, data.order[index]);
                    }
                },
                onRemoveCallback = list =>
                {
                    data.order.RemoveAt(list.index);
                    SaveData();
                },
                onReorderCallback = _ => SaveData()
            };

            macroReorderList = new ReorderableList(data.macroOrder, typeof(string), true, true, false, true)
            {
                drawHeaderCallback = rect =>
                {
                    EditorGUI.LabelField(rect, $"Macro Prefixes ({data.macroOrder.Count})  —  Drag to reorder");
                },
                drawElementCallback = (rect, index, active, focused) =>
                {
                    if (index >= 0 && index < data.macroOrder.Count)
                    {
                        EditorGUI.LabelField(rect, data.macroOrder[index]);
                    }
                },
                onRemoveCallback = list =>
                {
                    data.macroOrder.RemoveAt(list.index);
                    SaveData();
                },
                onReorderCallback = _ => SaveData()
            };
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(6);

            // --- Config file ---
            EditorGUILayout.LabelField("Config File", EditorStyles.boldLabel);
            EditorGUILayout.BeginHorizontal();
            var newConfig = (TextAsset)EditorGUILayout.ObjectField(configAsset, typeof(TextAsset), false);
            if (newConfig != configAsset)
            {
                SetConfigAsset(newConfig);
            }
            if (GUILayout.Button("New", GUILayout.Width(40)))
            {
                CreateNewConfig();
            }
            EditorGUILayout.EndHorizontal();

            bool hasConfig = configAsset != null;

            if (!hasConfig)
            {
                EditorGUILayout.HelpBox(
                    "Drag a .json config file or click New to create one.", MessageType.Info);
            }

            EditorGUILayout.Space(4);

            // --- Target folder ---
            using (new EditorGUI.DisabledScope(!hasConfig))
            {
                EditorGUILayout.LabelField("Target Folder", EditorStyles.boldLabel);
                var newFolder = (DefaultAsset)EditorGUILayout.ObjectField(
                    folder, typeof(DefaultAsset), false);
                if (newFolder != folder)
                {
                    folder = newFolder;
                    if (hasConfig)
                    {
                        SaveData();
                    }
                }
            }

            EditorGUILayout.Space(4);

            bool validFolder = hasConfig && folder != null
                && AssetDatabase.IsValidFolder(AssetDatabase.GetAssetPath(folder));

            using (new EditorGUI.DisabledScope(!validFolder))
            {
                if (GUILayout.Button("Scan", GUILayout.Height(26)))
                {
                    Scan();
                }
            }

            if (scannedFiles > 0)
            {
                EditorGUILayout.HelpBox(
                    $"{scannedFiles} files  —  {foundUsings} unique usings", MessageType.Info);
            }

            EditorGUILayout.Space(4);

            // --- Macro sort ---
            EditorGUILayout.BeginHorizontal();
            var newMacro = EditorGUILayout.ToggleLeft("Macro Sort", data.useMacroSort, GUILayout.Width(90));
            if (newMacro != data.useMacroSort)
            {
                data.useMacroSort = newMacro;
                if (configAsset != null)
                {
                    SaveData();
                }
            }
            using (new EditorGUI.DisabledScope(!data.useMacroSort || data.macroOrder.Count == 0))
            {
                if (GUILayout.Button("Sort A-Z", GUILayout.Height(20)))
                {
                    SortMacroAZ();
                }
                if (GUILayout.Button("Sort Length", GUILayout.Height(20)))
                {
                    SortMacroByLength();
                }
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(2);

            scroll = EditorGUILayout.BeginScrollView(scroll);

            if (data.useMacroSort)
            {
                macroReorderList?.DoLayoutList();
                EditorGUILayout.Space(4);
            }

            // --- Usings sort ---
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("Usings", EditorStyles.boldLabel, GUILayout.Width(50));
            using (new EditorGUI.DisabledScope(data.order.Count == 0))
            {
                if (GUILayout.Button("Sort A-Z", GUILayout.Height(20)))
                {
                    SortList();
                }
                if (GUILayout.Button("Sort Length", GUILayout.Height(20)))
                {
                    SortByLength();
                }
            }
            EditorGUILayout.EndHorizontal();

            reorderList?.DoLayoutList();
            EditorGUILayout.EndScrollView();

            GUILayout.FlexibleSpace();

            using (new EditorGUI.DisabledScope(!validFolder || data.order.Count == 0))
            {
                if (GUILayout.Button("Apply", GUILayout.Height(28)))
                {
                    Apply();
                }
            }

            EditorGUILayout.Space(4);
        }

        private void Scan()
        {
            var assetPath = AssetDatabase.GetAssetPath(folder);
            var fullPath = Path.GetFullPath(assetPath);
            var files = Directory.GetFiles(fullPath, "*.cs", SearchOption.AllDirectories);

            var found = new HashSet<string>();

            foreach (var file in files)
            {
                foreach (var line in File.ReadAllLines(file))
                {
                    if (UsingDirective.IsMatch(line))
                    {
                        found.Add(line.Trim());
                    }
                }
            }

            var kept = data.order.Where(found.Contains).ToList();
            var added = found.Where(u => !kept.Contains(u)).OrderBy(u => u).ToList();

            data.order.Clear();
            data.order.AddRange(kept);
            data.order.AddRange(added);

            // Extract macro prefixes
            var prefixes = new HashSet<string>();
            foreach (var u in data.order)
            {
                prefixes.Add(ExtractMacroPrefix(u, data.order));
            }
            var keptMacros = data.macroOrder.Where(prefixes.Contains).ToList();
            var addedMacros = prefixes.Where(p => !keptMacros.Contains(p)).OrderBy(p => p).ToList();
            data.macroOrder.Clear();
            data.macroOrder.AddRange(keptMacros);
            data.macroOrder.AddRange(addedMacros);

            scannedFiles = files.Length;
            foundUsings = found.Count;

            SaveData();
            RebuildList();
        }

        private void Apply()
        {
            var assetPath = AssetDatabase.GetAssetPath(folder);
            var fullPath = Path.GetFullPath(assetPath);
            var files = Directory.GetFiles(fullPath, "*.cs", SearchOption.AllDirectories);
            int modified = 0;

            foreach (var file in files)
            {
                if (SortFileUsings(file))
                {
                    modified++;
                }
            }

            AssetDatabase.Refresh();
            EditorUtility.DisplayDialog("Using Sort",
                $"Modified {modified} / {files.Length} files.", "OK");
        }

        private bool SortFileUsings(string filePath)
        {
            var text = File.ReadAllText(filePath);
            var nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();

            var indices = new List<int>();
            var usings = new List<string>();

            for (int i = 0; i < lines.Count; i++)
            {
                if (UsingDirective.IsMatch(lines[i]))
                {
                    indices.Add(i);
                    usings.Add(lines[i].Trim());
                }
            }

            if (usings.Count == 0)
            {
                return false;
            }

            var sorted = usings
                .OrderBy(u =>
                {
                    int idx = data.order.IndexOf(u);
                    return idx >= 0 ? idx : int.MaxValue;
                })
                .ThenBy(u => u)
                .ToList();

            if (usings.SequenceEqual(sorted))
            {
                return false;
            }

            for (int i = 0; i < indices.Count; i++)
            {
                var original = lines[indices[i]];
                var whitespace = original.Substring(0, original.Length - original.TrimStart().Length);
                lines[indices[i]] = whitespace + sorted[i];
            }

            File.WriteAllText(filePath, string.Join(nl, lines));
            return true;
        }
    }
}
