using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;
using UnityEngine;

namespace Engine.Tests.EditMode{
    /// <summary>Keeps what Docs/Tools/select_tests.py picks tests by complete: the areas of the fixtures and the file map.</summary>
    [Category(TestAreas.Engine)]
    public class TestAreasTests{
        private static readonly string[] Areas = typeof(TestAreas).GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(f => f.Name != nameof(TestAreas.Prefix)).Select(f => (string)f.GetRawConstantValue()).ToArray();

        [Serializable]
        private class Map{
            public string[] world;
            public Rule[] rules;
        }

        [Serializable]
        private class Rule{
            public string path;
            public string[] run;
        }

        private static string Root => Directory.GetParent(Application.dataPath)!.FullName;

        private static Map ReadMap(){
            return JsonUtility.FromJson<Map>(File.ReadAllText(Path.Combine(Root, "Docs/Tools/test_areas.json")));
        }

        private static Rule[] Rules(){
            Rule[] rules = ReadMap().rules;
            Assert.Greater(rules.Length, 50, "the rules of Docs/Tools/test_areas.json");
            return rules;
        }

        /// <summary>* stays inside a folder, ** does not, as in select_tests.py.</summary>
        private static Regex Pattern(string glob){
            return new Regex("^" + Regex.Escape(glob).Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*") + "$");
        }

        private static IEnumerable<Type> Fixtures(){
            return typeof(TestAreasTests).Assembly.GetTypes().Where(t => !t.IsAbstract && t.GetMethods()
                .Any(m => m.GetCustomAttributes(true).Any(a => a is ISimpleTestBuilder or ITestBuilder)));
        }

        [Test]
        public void EveryFixture_HasOneArea(){
            List<string> wrong = new();
            int fixtures = 0;
            foreach (Type fixture in Fixtures()){
                fixtures++;
                string[] own = TestAreas.Of(fixture);
                if (own.Length != 1 || !Areas.Contains(own[0])) wrong.Add($"{fixture.Name}: {(own.Length == 0 ? "none" : string.Join(", ", own))}");
            }

            Assert.Greater(fixtures, 100, "the fixtures of this assembly");
            Assert.IsEmpty(wrong, $"every fixture needs one [Category(TestAreas.…)], or no pull request runs it:\n{string.Join("\n", wrong)}");
        }

        [Test]
        public void SlowTests_AreExplicit_AndNamedAfterTheirArea(){
            int slow = 0;
            foreach (Type fixture in Fixtures())
            foreach (MethodInfo method in fixture.GetMethods()){
                Assert.IsFalse(method.GetCustomAttributes<CategoryAttribute>(true).Any(c => c.Name == TestTiers.Slow), $"{fixture.Name}.{method.Name}: [SlowTest] instead of the category");
                if (method.GetCustomAttribute<SlowTestAttribute>() == null) continue;
                slow++;
                MethodWrapper wrapper = new(fixture, method);
                foreach (Test test in new Test[]{ new TestMethod(wrapper), new ParameterizedMethodSuite(wrapper) }){
                    new SlowTestAttribute().ApplyToTest(test);
                    Assert.AreEqual(RunState.Explicit, test.RunState, method.Name);
                    CollectionAssert.AreEquivalent(new[]{ "Slow", "Slow" + TestAreas.Of(fixture)[0].Substring(TestAreas.Prefix.Length) }, test.Properties[PropertyNames.Category], $"{test.GetType().Name} {method.Name}");
                }
            }

            Assert.Greater(slow, 0);
        }

        /// <summary>A file no rule names makes a pull request run everything; a rule without a file is a folder that has moved.</summary>
        [Test]
        public void EveryFile_HasARule_AndEveryRuleAFile(){
            Rule[] rules = Rules();
            Regex[] patterns = rules.Select(r => Pattern(r.path)).ToArray();
            HashSet<int> used = new();
            List<string> missing = new();
            foreach (string folder in new[]{ "Assets", "Packages", "ProjectSettings" })
            foreach (string file in Directory.EnumerateFiles(Path.Combine(Root, folder), "*", SearchOption.AllDirectories)){
                string path = file.Substring(Root.Length + 1).Replace('\\', '/');
                // The scene a crashed test run leaves behind is no part of the project.
                if (path.EndsWith(".meta") || path.StartsWith("Assets/InitTestScene")) continue;
                int rule = Array.FindIndex(patterns, p => p.IsMatch(path));
                if (rule < 0) missing.Add(path);
                else used.Add(rule);
            }

            Assert.IsEmpty(missing, $"no rule in Docs/Tools/test_areas.json for:\n{string.Join("\n", missing.Take(20))}");
            string[] idle = rules.Where((r, i) => Regex.IsMatch(r.path, "^(Assets|Packages|ProjectSettings)/") && !used.Contains(i)).Select(r => r.path).ToArray();
            Assert.IsEmpty(idle, $"no file for the rules:\n{string.Join("\n", idle)}");
        }

        [Test]
        public void Rules_NameKnownAreas(){
            HashSet<string> known = new(Areas.Select(a => a.Substring(TestAreas.Prefix.Length))){ TestTiers.Smoke, "PlayMode", "Window", "World", "WholeWorld", "All", "Fixture" };
            foreach (string area in ReadMap().world) Assert.IsTrue(Areas.Contains(TestAreas.Prefix + area), $"world: {area}");
            foreach (Rule rule in Rules())
            foreach (string word in rule.run)
                Assert.IsTrue(known.Contains(word), $"{rule.path}: {word}");
        }
    }
}
