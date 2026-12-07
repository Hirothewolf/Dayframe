using FSO.Content;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FSO.SimAntics.Utils
{
    public static class SimitoneNeighbourGenerator
    {
        public static uint TEMPLATE_GUID = 0x7FD96B54;

        // Work on a detached resource. A failed creation must never alter the
        // shared adult/pet template held by the global object provider.
        private static GameObject PrepareCharacter(uint guid, SimTemplateCreateInfo info, int userID)
        {
            if (info == null || info.BodyStringReplace == null) throw new ArgumentException("Character information is incomplete.", nameof(info));
            var content = Content.Content.Get();
            var template = content.WorldObjects.Get(info.CustomGUID ?? TEMPLATE_GUID);
            if (template == null) throw new InvalidDataException("Character template is unavailable.");
            var source = template.Resource.MainIff;
            var chunks = source.ListAll();
            var data = chunks.Select(x => x.OriginalData).ToArray();
            var flags = chunks.Select(x => x.ChunkFlags).ToArray();
            var states = chunks.Select(x => x.RuntimeInfo).ToArray();
            var iff = new IffFile { RetainChunkData = true };
            using (var stream = new MemoryStream())
            {
                try { source.Write(stream); }
                finally
                {
                    // The existing writer updates these metadata fields even on
                    // failure. Restore the shared template's previous metadata.
                    for (int i = 0; i < chunks.Count; i++)
                    {
                        chunks[i].OriginalData = data[i];
                        chunks[i].ChunkFlags = flags[i];
                        chunks[i].RuntimeInfo = states[i];
                    }
                }
                stream.Position = 0;
                iff.Read(stream);
            }
            var objd = iff.Get<OBJD>(template.OBJ.ChunkID);
            if (objd == null) throw new InvalidDataException("Character template OBJD is missing.");
            objd.GUID = guid;
            objd.ChunkLabel = "user" + userID.ToString("D5") + " - " + info.Name;
            var ctss = iff.Get<CTSS>(2000);
            if (ctss == null)
            {
                ctss = new CTSS { ChunkID = 2000, ChunkType = "CTSS", ChunkLabel = "", ChunkProcessed = true, AddedByPatch = true };
                iff.AddChunk(ctss);
            }
            // Dayframe (Spec §7.5): clear inherited template language sets (e.g. TemplateDog/TemplateCat "Luna")
            // so the player's chosen name and bio display in every DisplayLangCode.
            for (int lang = 0; lang < ctss.LanguageSets.Length; lang++)
                ctss.LanguageSets[lang].Strings = new STRItem[0];
            ctss.InsertString(0, new STRItem { Value = info.Name ?? "", Comment = "" });
            ctss.InsertString(1, new STRItem { Value = info.Bio ?? "", Comment = "" });
            ctss.ChunkProcessed = true;
            ctss.AddedByPatch = true;
            objd.CatalogStringsID = 2000;
            var strings = iff.Get<STR>(200);
            if (strings == null) throw new InvalidDataException("Character template body strings are missing.");
            foreach (var item in info.BodyStringReplace) strings.SetString(item.Key, item.Value);
            return new GameObject
            {
                GUID = guid, OBJ = objd,
                Resource = new GameObjectResource(iff, null, null, "new-character", content)
            };
        }

        /// <summary>
        /// Dayframe (SPEC-GROW-01 G6): rebuilds the character of an existing GUID from the human template (the same clone the character
        /// creation makes) and replaces the old character file through the neighbourhood provider. The neighbour record is not touched.
        /// </summary>
        public static GameObject ReplaceCharacter(uint guid, SimTemplateCreateInfo info, out Action undo)
        {
            var neighborhood = Content.Content.Get().Neighborhood;
            return neighborhood.ReplaceCharacter(guid, userID => PrepareCharacter(guid, info, userID), out undo);
        }

        public static void PrepareTemplatePerson(uint guid, SimTemplateCreateInfo info)
        {
            var neighborhood = Content.Content.Get().Neighborhood;
            neighborhood.SaveNewNeighbour(PrepareCharacter(guid, info, neighborhood.NextSim));
        }

        public static FAMI CreateFamily(string name, int count, SimTemplateCreateInfo[] infos)
        {
            if (count <= 0 || infos == null || infos.Length != count || infos.Any(x => x == null))
                throw new ArgumentException("Family members and creation information do not match.");
            FAMs familyName;
            var family = PrepareFamily(name, count, out familyName);
            var neighborhood = Content.Content.Get().Neighborhood;
            var characters = new List<GameObject>();
            var neighbors = new List<Neighbour>();
            var reserved = new HashSet<short>();
            for (int i = 0; i < count; i++)
            {
                var guid = family.FamilyGUIDs[i];
                characters.Add(PrepareCharacter(guid, infos[i], neighborhood.NextSim + i));
                var personData = infos[i].MakePersonData();
                personData[61] = (short)family.ChunkID;
                neighbors.Add(PrepareNeighbor(guid, 9, personData, reserved));
            }
            neighborhood.SaveNewNeighbours(characters, neighbors, family, familyName, true);
            return family;
        }

        public static Neighbour CreateNeighbor(uint guid, SimTemplateCreateInfo info)
        {
            var neighborhood = Content.Content.Get().Neighborhood;
            var character = PrepareCharacter(guid, info, neighborhood.NextSim);
            var neighbor = PrepareNeighbor(guid, 9, info.MakePersonData(), new HashSet<short>());
            neighborhood.SaveNewNeighbours(new[] { character }, new[] { neighbor });
            return neighbor;
        }

        private static FAMI PrepareFamily(string name, int count, out FAMs familyName)
        {
            if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
            var neighborhood = Content.Content.Get().Neighborhood;
            var families = neighborhood.MainResource.List<FAMI>() ?? new List<FAMI>();
            int id = 0;
            while (id <= short.MaxValue && (neighborhood.MainResource.Get<FAMI>((ushort)id) != null
                || neighborhood.MainResource.Get<FAMs>((ushort)id) != null)) id++;
            if (id > short.MaxValue) throw new InvalidDataException("Family identifiers are exhausted.");
            var guids = new uint[count];
            for (int i = 0; i < count; i++) guids[i] = GenerateGUID(guids);
            var family = new FAMI
            {
                ChunkID = (ushort)id, ChunkLabel = "", ChunkProcessed = true, ChunkType = "FAMI", AddedByPatch = true,
                FamilyGUIDs = guids, FamilyNumber = checked(families.Select(x => x.FamilyNumber).DefaultIfEmpty(-1).Max() + 1),
                Unknown = 24, Budget = 20000
            };
            familyName = new FAMs { ChunkID = (ushort)id, ChunkLabel = "", ChunkProcessed = true, ChunkType = "FAMs", AddedByPatch = true };
            familyName.InsertString(0, new STRItem { Value = name, Comment = "" });
            return family;
        }

        // Retained for existing callers that explicitly build an in-memory family.
        // Complete CAS creation uses the grouped overload above.
        public static FAMI CreateFamily(string name, int count)
        {
            FAMs familyName;
            var family = PrepareFamily(name, count, out familyName);
            var resource = Content.Content.Get().Neighborhood.MainResource;
            resource.AddChunk(family);
            resource.AddChunk(familyName);
            return family;
        }

        public static uint GenerateGUID(uint[] avoid)
        {
            var content = Content.Content.Get();
            lock (content.WorldObjects.Entries)
            {
                var random = new Random();
                uint guid;
                do { guid = (uint)random.Next(1, int.MaxValue); }
                while (content.WorldObjects.Entries.ContainsKey(guid) || avoid.Contains(guid)
                    || content.Neighborhood.Neighbors.NeighbourByID.Values.Any(x => x.GUID == guid));
                return guid;
            }
        }

        private static Neighbour PrepareNeighbor(uint guid, int personMode, short[] personData, HashSet<short> reserved)
        {
            var existing = Content.Content.Get().Neighborhood.Neighbors;
            int id = 1;
            while (id <= short.MaxValue && (existing.NeighbourByID.ContainsKey((short)id)
                || existing.Entries.Any(x => x.NeighbourID == id) || reserved.Contains((short)id))) id++;
            if (id > short.MaxValue) throw new InvalidDataException("Neighbor identifiers are exhausted.");
            reserved.Add((short)id);
            return new Neighbour
            {
                Name = "iffname", NeighbourID = (short)id, GUID = guid,
                Relationships = new Dictionary<int, List<short>>(), PersonMode = personMode, PersonData = personData
            };
        }

        public static Neighbour AddNeighbor(uint guid, int personMode, short[] personData)
        {
            var neighbor = PrepareNeighbor(guid, personMode, personData, new HashSet<short>());
            Content.Content.Get().Neighborhood.Neighbors.AddNeighbor(neighbor);
            return neighbor;
        }
    }

    public class SimTemplateCreateInfo {
        public string Name;
        public string Bio;
        public short Gender;
        public short SkinTone;
        public bool Child;
        public short FamilyID;
        public short[] PersonalityPoints = new short[5];
        public uint? CustomGUID;

        public Dictionary<int, string> BodyStringReplace;

        //code is mafat, etc
        public SimTemplateCreateInfo(string code, string skin)
        {
            //mcchd, mafat, etc
            Child = code[1] == 'c';
            var gender = code[0];
            var bodytype = code.Substring(2, 3);
            var codeunisex = (Child) ? "uchd" : (gender+bodytype);
            BodyStringReplace = new Dictionary<int, string>()
            {
                {0, Child?"child":"adult" },
                {12, (gender == 'm')?"male":"female" },
                {13, Child?"9":"27" },
                {14, skin },
                {15, "n"+codeunisex+"_01,BODY=n"+codeunisex+skin+"_01" },
                {16, "n"+codeunisex+"_01,BODY=u"+gender+bodytype+skin+(Child?"undies":"lguard")+"_01" },

                {27, (gender == 'm')?",BODY=f"+gender+bodytype+skin+"_01":"ff"+bodytype+"_01,BODY=ff"+bodytype+skin+"_01" },
                {28, (gender == 'm')?"HmLO,HAND=gmao_yeti":"HfLO,HAND=gfao_bear1" },
                {29, (gender == 'm')?"HmRO,HAND=gmao_yeti":"HfRO,HAND=gfao_bear1" },
                {30, (Child)?"ADDED":("f100"+code+"_original,BODY=f100"+code+skin+"_original") },
                {31, "s100"+code+"_original,BODY=s100"+code+skin+"_original" },
                {32, "l100"+code+"_original,BODY=l100"+code+skin+"_original" },
                {33, "w100"+code+"_original,BODY=w100"+code+skin+"_original" },
                {34, (Child)?"ADDED":("h533"+code+"_zoot,BODY=h533"+code+skin+"_zoot") },
            };

            Gender = (short)((gender == 'f') ? 1 : 0);
            switch (skin)
            {
                case "lgt":
                    SkinTone = 0; break;
                case "med":
                    SkinTone = 1; break;
                case "drk":
                    SkinTone = 2; break;
            }
        }

        public SimTemplateCreateInfo(string petType, bool gender)
        {
            //kat/dog. 
            Child = false;
            BodyStringReplace = new Dictionary<int, string>()
            {
                {0, petType },
                {12, ((petType == "kat")?"cat":"dog") + ((!gender)?"male":"female") },
                {13, Child?"9":"27" },
            };

            Gender = (short)((gender) ? 1 : 0);
            SkinTone = 0;
        }

        public short[] MakePersonData()
        {
            var pd = new short[88];
            var rand = new Random();

            pd[2] = PersonalityPoints[0];
            pd[3] = PersonalityPoints[1];
            pd[5] = PersonalityPoints[2];
            pd[6] = PersonalityPoints[3];
            pd[7] = PersonalityPoints[4];

            pd[13] = (short)(500+rand.Next(5)*100);
            pd[14] = (short)(500 + rand.Next(5) * 100);

            pd[16] = 600;

            pd[26] = 600;

            //personality init
            //same as init traits on avatar
            var need = new int[] { 1, 3, 3, 3 };
            //none 0
            //low <4
            //med <7
            //hi otherwise
            for (int i=46; i<56; i++)
            {
                var pers = rand.Next(10);

                int nindex;
                if (pers == 0)
                    nindex = 0;
                else if (pers < 4)
                    nindex = 1;
                else if (pers < 7)
                    nindex = 2;
                else
                    nindex = 3;

                bool good = need[nindex] > 0;
                if (!good) i--; //try again
                else
                {
                    need[nindex]--;
                    pd[i] = (short)(pers * 100);
                }
            }

            pd[58] = (short)(Child ? 9 : 27);
            pd[60] = SkinTone;
            pd[61] = FamilyID;
            pd[65] = Gender;

            return pd;
        }
    }
}
