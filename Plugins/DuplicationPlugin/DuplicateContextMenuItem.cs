using AtlasTexturePlugin;
using DuplicationPlugin.Windows;
using Frosty.Core;
using Frosty.Core.Viewport;
using Frosty.Core.Windows;
using Frosty.Hash;
using FrostySdk;
using FrostySdk.Ebx;
using FrostySdk.IO;
using FrostySdk.Managers;
using FrostySdk.Resources;
using MeshSetPlugin.Resources;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;

namespace DuplicationPlugin
{
    public class DuplicationTool
    {
        #region --Extensions--

        public class SoundWaveExtension : DuplicateAssetExtension
        {
            public override string AssetType => "SoundWaveAsset";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                EbxAssetEntry refEntry = base.DuplicateAsset(entry, newName, createNew, newType);

                EbxAsset refAsset = App.AssetManager.GetEbx(refEntry);
                dynamic refRoot = refAsset.RootObject;

                foreach (dynamic chkref in refRoot.Chunks)
                {
                    ChunkAssetEntry soundChunk = App.AssetManager.GetChunkEntry(chkref.ChunkId);
                    ChunkAssetEntry newSoundChunk = DuplicateChunk(soundChunk);
                    chkref.ChunkId = newSoundChunk.Id;
                }
                App.AssetManager.ModifyEbx(refEntry.Name, refAsset);

                return refEntry;
            }
        }

        public class PathfindingExtension : DuplicateAssetExtension
        {

            public override string AssetType => "PathfindingBlobAsset";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                EbxAssetEntry refEntry = base.DuplicateAsset(entry, newName, createNew, newType);

                EbxAsset refAsset = App.AssetManager.GetEbx(refEntry);
                dynamic refRoot = refAsset.RootObject;
                ChunkAssetEntry pathfindingChunk = App.AssetManager.GetChunkEntry(refRoot.Blob.BlobId);
                if (pathfindingChunk != null)
                {
                    ChunkAssetEntry newPathfindingChunk = DuplicateChunk(pathfindingChunk);
                    if (newPathfindingChunk != null)
                    {
                        refRoot.Blob.BlobId = pathfindingChunk.Id;
                    }
                }

                App.AssetManager.ModifyEbx(refEntry.Name, refAsset);

                return refEntry;
            }
        }

        #region --Bundles--

        public class BlueprintBundleExtension : DuplicateAssetExtension
        {
            public override string AssetType => "BlueprintBundle";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                // Duplicate the ebx
                EbxAssetEntry newEntry = base.DuplicateAsset(entry, newName, createNew, newType);

                // Add new bundle
                BundleEntry oldBundle = App.AssetManager.GetBundleEntry(newEntry.AddedBundles[0]);
                BundleEntry newBundle = App.AssetManager.AddBundle("win32/" + newName.ToLower(), BundleType.BlueprintBundle, oldBundle.SuperBundleId);

                newEntry.AddedBundles.Clear();
                newEntry.AddedBundles.Add(App.AssetManager.GetBundleId(newBundle));

                newBundle.Blueprint = newEntry;

                return newEntry;
            }
        }

        public class SubWorldDataExtension : DuplicateAssetExtension
        {
            public override string AssetType => "SubWorldData";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                // Duplicate the ebx
                EbxAssetEntry newEntry = base.DuplicateAsset(entry, newName, createNew, newType);

                // Add new bundle
                BundleEntry oldBundle = App.AssetManager.GetBundleEntry(newEntry.AddedBundles[0]);
                BundleEntry newBundle = App.AssetManager.AddBundle("win32/" + newName.ToLower(), BundleType.SubLevel, oldBundle.SuperBundleId);

                newEntry.AddedBundles.Clear();
                newEntry.AddedBundles.Add(App.AssetManager.GetBundleId(newBundle));

                newBundle.Blueprint = newEntry;
                newEntry.LinkAsset(entry);

                return newEntry;
            }
        }

        #endregion

        #region --Meshes--

        public class ClothWrappingExtension : DuplicateAssetExtension
        {
            public override string AssetType => "ClothWrappingAsset";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                // Duplicate the ebx
                EbxAssetEntry newEntry = base.DuplicateAsset(entry, newName, createNew, newType);
                EbxAsset newAsset = App.AssetManager.GetEbx(newEntry);
                dynamic newRoot = newAsset.RootObject;

                // Duplicate the res
                ResAssetEntry resEntry = App.AssetManager.GetResEntry(newRoot.ClothWrappingAssetResource);
                ResAssetEntry newResEntry = DuplicateRes(resEntry, newEntry.Name, ResourceType.EAClothEntityData);

                // Update the ebx
                newRoot.ClothWrappingAssetResource = newResEntry.ResRid;
                newEntry.LinkAsset(newResEntry);

                // Modify the ebx
                App.AssetManager.ModifyEbx(newEntry.Name, newAsset);

                return newEntry;
            }
        }

        public class ClothExtension : DuplicateAssetExtension
        {
            public override string AssetType => "ClothAsset";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                // Duplicate the ebx
                EbxAssetEntry newEntry = base.DuplicateAsset(entry, newName, createNew, newType);
                EbxAsset newAsset = App.AssetManager.GetEbx(newEntry);
                dynamic newRoot = newAsset.RootObject;

                // Duplicate the res
                ResAssetEntry resEntry = App.AssetManager.GetResEntry(newRoot.ClothAssetResource);
                ResAssetEntry newResEntry = DuplicateRes(resEntry, newEntry.Name, ResourceType.EAClothAssetData);

                // Update the ebx
                newRoot.ClothAssetResource = newResEntry.ResRid;
                newEntry.LinkAsset(newResEntry);

                // Modify the ebx
                App.AssetManager.ModifyEbx(newEntry.Name, newAsset);

                return newEntry;
            }
        }

        public class ObjectVariationExtension : DuplicateAssetExtension
        {
            public override string AssetType => "ObjectVariation";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                EbxAssetEntry newAssetEntry = base.DuplicateAsset(entry, newName, createNew, newType);

                //Get the ebx and root object from our duped entry
                EbxAsset newEbx = App.AssetManager.GetEbx(newAssetEntry);
                dynamic newRootObject = newEbx.RootObject;

                // Get the ebx and root object from the original entry
                EbxAsset oldEbx = App.AssetManager.GetEbx(entry);
                dynamic oldRootObject = oldEbx.RootObject;

                // The NameHash needs to be the 32 bit Fnv1 of the lowercased name
                newRootObject.NameHash = (uint)Utils.HashString(newName, true);

                // SWBF2 has fancy res files for object variations, we need to dupe these. Other games just need the namehash
                if (ProfilesLibrary.IsLoaded(ProfileVersion.StarWarsBattlefrontII))
                {
                    // Get the original name hash, this will be useful for when we change it
                    uint nameHash = oldRootObject.NameHash;

                    // find a Mesh Variation entry with our NameHash
                    MeshVariation meshVariation = MeshVariationDb.FindVariations(nameHash, true).First();

                    // Get meshSet
                    EbxAssetEntry meshEntry = App.AssetManager.GetEbxEntry(meshVariation.MeshGuid);
                    EbxAsset meshAsset = App.AssetManager.GetEbx(meshEntry);
                    dynamic meshRoot = meshAsset.RootObject;
                    ResAssetEntry meshRes = App.AssetManager.GetResEntry(meshRoot.MeshSetResource);
                    MeshSet meshSet = App.AssetManager.GetResAs<MeshSet>(meshRes);

                    foreach (object matObject in newEbx.RootObjects) // For each material in the new variation
                    {
                        // Check if this is actually a material
                        if (TypeLibrary.IsSubClassOf(matObject.GetType(), "MeshMaterialVariation") && ((dynamic)matObject).Shader.TextureParameters.Count == 0)
                        {
                            // Get the material object as a dynamic, so we can see and edit its properties
                            dynamic matProperties = matObject as dynamic;

                            AssetClassGuid guid = matProperties.GetInstanceGuid();

                            foreach (MeshVariationMaterial mvm in meshVariation.Materials) // For each material in the original assets MVDB Entry
                            {
                                if (mvm.MaterialVariationClassGuid == guid.ExportedGuid) //If it has the same guid
                                {
                                    // We then use its texture params as the texture params in the variation
                                    foreach (dynamic texParam in (dynamic)mvm.TextureParameters)
                                    {
                                        matProperties.Shader.TextureParameters.Add(texParam);
                                    }
                                    break;
                                }
                            }
                        }
                    }

                    // Dupe sbd
                    ResAssetEntry resEntry = App.AssetManager.GetResEntry(entry.Name.ToLower() + "/" + meshEntry.Filename + "_" + (uint)Utils.HashString(meshEntry.Name, true) + "/shaderblocks_variation/blocks");
                    ResAssetEntry newResEntry = DuplicateRes(resEntry, newName.ToLower() + "/" + meshEntry.Filename + "_" + (uint)Utils.HashString(meshEntry.Name, true) + "/shaderblocks_variation/blocks", ResourceType.ShaderBlockDepot);
                    ShaderBlockDepot newShaderBlockDepot = App.AssetManager.GetResAs<ShaderBlockDepot>(newResEntry);

                    for (int i = 0; i < newShaderBlockDepot.ResourceCount; i++)
                    {
                        ShaderBlockResource res = newShaderBlockDepot.GetResource(i);
                        if (!(res is MeshParamDbBlock))
                            res.ChangeHash(newRootObject.NameHash);
                    }

                    // Change the references in the sbd
                    for (int lod = 0; lod < meshSet.Lods.Count; lod++)
                    {
                        ShaderBlockEntry sbEntry = newShaderBlockDepot.GetSectionEntry(lod);
                        ShaderBlockMeshVariationEntry sbMvEntry = newShaderBlockDepot.GetResource(sbEntry.Index + 1) as ShaderBlockMeshVariationEntry;

                        sbEntry.SetHash(meshSet.NameHash, newRootObject.NameHash, lod);
                        sbMvEntry.SetHash(meshSet.NameHash, newRootObject.NameHash, lod);
                    }

                    App.AssetManager.ModifyRes(newResEntry.Name, newShaderBlockDepot);
                    newAssetEntry.LinkAsset(newResEntry);
                }

                App.Logger.Log("Duped {0} with a namehash of {1}", newAssetEntry.Filename, newRootObject.NameHash.ToString());

                App.AssetManager.ModifyEbx(newName, newEbx);
                return newAssetEntry;
            }
        }

        public class MeshExtension : DuplicateAssetExtension
        {
            public override string AssetType => "MeshAsset";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                //2017 battlefront meshes always have lowercase names. This doesn't apply to all games, but its still safer to do so
                newName = newName.ToLower();
                
                // Duplicate the ebx
                EbxAssetEntry newEntry = base.DuplicateAsset(entry, newName, createNew, newType);
                EbxAsset newAsset = App.AssetManager.GetEbx(newEntry);

                // Get the original asset root object data
                EbxAsset asset = App.AssetManager.GetEbx(entry);
                dynamic meshProperties = asset.RootObject;
                dynamic newMeshProperties = newAsset.RootObject;

                //Get the original res entry and duplicate it
                ResAssetEntry resAsset = App.AssetManager.GetResEntry(meshProperties.MeshSetResource);
                ResAssetEntry newResAsset = DuplicateRes(resAsset, newName, ResourceType.MeshSet);

                //Since this is a mesh we need to get the meshSet for the duplicated entry and set it up
                MeshSet meshSet = App.AssetManager.GetResAs<MeshSet>(newResAsset);
                meshSet.FullName = newResAsset.Name;

                //Go through all of the lods and duplicate their chunks
                foreach (MeshSetLod lod in meshSet.Lods)
                {
                    lod.Name = newResAsset.Name;
                    //Double check that the lod actually has a chunk id. If it doesn't this means the data is inline and we don't need to worry
                    if (lod.ChunkId != Guid.Empty)
                    {
                        //Get the original chunk and dupe it
                        ChunkAssetEntry chunk = App.AssetManager.GetChunkEntry(lod.ChunkId);
                        ChunkAssetEntry newChunk = DuplicateChunk(chunk);

                        //Now set the params for the lod
                        lod.ChunkId = newChunk.Id;

                        //Link the res and chunk
                        newResAsset.LinkAsset(newChunk);
                    }
                }

                //Set our new mesh's properties
                newMeshProperties.MeshSetResource = newResAsset.ResRid;
                newMeshProperties.NameHash = (uint)Utils.HashString(newName);

                //Link the res and ebx
                newEntry.LinkAsset(newResAsset);

                // Stuff for SBDs since SWBF2 is weird
                if (ProfilesLibrary.IsLoaded(ProfileVersion.StarWarsBattlefrontII))
                {
                    // Restore the texture params
                    MeshVariation meshVariation = MeshVariationDb.GetVariations(entry.Guid).Variations[0];

                    foreach (object matObject in newAsset.Objects) // For each material in the new variation
                    {
                        // Check if this is actually a material
                        if (TypeLibrary.IsSubClassOf(matObject.GetType(), "MeshMaterial") && ((dynamic)matObject).Shader.TextureParameters.Count == 0)
                        {
                            // Get the material object as a dynamic, so we can see and edit its properties
                            dynamic matProperties = matObject as dynamic;

                            AssetClassGuid guid = matProperties.GetInstanceGuid();

                            foreach (MeshVariationMaterial mvm in meshVariation.Materials) // For each material in the original assets MVDB Entry
                            {
                                if (mvm.MaterialGuid == guid.ExportedGuid) // If it has the same guid
                                {
                                    // We then use its texture params as the texture params in the variation
                                    foreach (dynamic texParam in (dynamic)mvm.TextureParameters)
                                    {
                                        matProperties.Shader.TextureParameters.Add(texParam);
                                    }
                                    break;
                                }
                            }
                        }
                    }

                    // Duplicate the sbd
                    ResAssetEntry oldShaderBlock = App.AssetManager.GetResEntry(entry.Name.ToLower() + "_mesh/blocks");
                    ResAssetEntry newShaderBlock = DuplicateRes(oldShaderBlock, newResAsset.Name + "_mesh/blocks", ResourceType.ShaderBlockDepot);
                    ShaderBlockDepot newShaderBlockDepot = App.AssetManager.GetResAs<ShaderBlockDepot>(newShaderBlock);

                    // TODO: hacky way to generate unique hashes
                    for (int i = 0; i < newShaderBlockDepot.ResourceCount; i++)
                    {
                        ShaderBlockResource res = newShaderBlockDepot.GetResource(i);
                        res.ChangeHash(meshSet.NameHash);
                    }

                    // Change the references in the sbd
                    for (int lod = 0; lod < meshSet.Lods.Count; lod++)
                    {
                        ShaderBlockEntry sbEntry = newShaderBlockDepot.GetSectionEntry(lod);
                        ShaderBlockMeshVariationEntry sbMvEntry = newShaderBlockDepot.GetResource(sbEntry.Index + 1) as ShaderBlockMeshVariationEntry;

                        // calculate new entry hash
                        sbEntry.SetHash(meshSet.NameHash, 0, lod);
                        sbMvEntry.SetHash(meshSet.NameHash, 0, lod);

                        // Update the mesh guid
                        for (int section = 0; section < meshSet.Lods[lod].Sections.Count; section++)
                        {
                            MeshParamDbBlock mesh = sbEntry.GetMeshParams(section);
                            mesh.MeshAssetGuid = newAsset.RootInstanceGuid;
                        }
                    }

                    App.AssetManager.ModifyRes(newShaderBlock.Name, newShaderBlockDepot);

                    newResAsset.LinkAsset(newShaderBlock);
                }

                //Modify the res and ebx
                App.AssetManager.ModifyRes(newResAsset.Name, meshSet);
                App.AssetManager.ModifyEbx(newName, newAsset);

                return newEntry;
            }
        }

        #endregion

        #region --Textures--

        public class AtlasTextureExtension : DuplicateAssetExtension
        {
            public override string AssetType => "AtlasTextureAsset";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                // Duplicate the ebx
                EbxAssetEntry newEntry = base.DuplicateAsset(entry, newName, createNew, newType);
                EbxAsset newAsset = App.AssetManager.GetEbx(newEntry);

                // Get the original asset root object data
                EbxAsset asset = App.AssetManager.GetEbx(entry);
                dynamic textureAsset = asset.RootObject;

                // Get the original chunk and res entries
                ResAssetEntry resEntry = App.AssetManager.GetResEntry(textureAsset.Resource);
                AtlasTexture texture = App.AssetManager.GetResAs<AtlasTexture>(resEntry);
                ChunkAssetEntry chunkEntry = App.AssetManager.GetChunkEntry(texture.ChunkId);

                // Duplicate the chunk
                ChunkAssetEntry newChunkEntry = DuplicateChunk(chunkEntry);

                // Duplicate the res
                ResAssetEntry newResEntry = DuplicateRes(resEntry, newName, ResourceType.AtlasTexture);
                ((dynamic)newAsset.RootObject).Resource = newResEntry.ResRid;
                AtlasTexture newTexture = App.AssetManager.GetResAs<AtlasTexture>(newResEntry);

                // Set the data in the Atlas Texture
                newTexture.SetData(texture.Width, texture.Height, newChunkEntry.Id, App.AssetManager);
                newTexture.SetNameHash((uint)Utils.HashString($"Output/Win32/{newResEntry.Name}.res", true));

                // Link the newly duplicated ebx, chunk, and res entries together
                newResEntry.LinkAsset(newChunkEntry);
                newEntry.LinkAsset(newResEntry);

                // Modify ebx and res
                App.AssetManager.ModifyEbx(newEntry.Name, newAsset);
                App.AssetManager.ModifyRes(newResEntry.Name, newTexture);

                return newEntry;
            }
        }

        public class SvgImageExtension : DuplicateAssetExtension
        {
            public override string AssetType => "SvgImage";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                EbxAssetEntry refEntry = base.DuplicateAsset(entry, newName, createNew, newType);

                EbxAsset refAsset = App.AssetManager.GetEbx(refEntry);
                dynamic refRoot = refAsset.RootObject;

                ResAssetEntry resEntry = App.AssetManager.GetResEntry(refRoot.Resource);

                ResAssetEntry newResEntry = DuplicateRes(resEntry, refEntry.Name, ResourceType.SvgImage);
                if (newResEntry != null)
                {
                    refRoot.Resource = newResEntry.ResRid;
                    App.AssetManager.ModifyEbx(refEntry.Name, refAsset);
                }

                return refEntry;
            }
        }

        public class TextureExtension : DuplicateAssetExtension
        {
            public override string AssetType => "TextureBaseAsset";

            public override EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                // Duplicate the ebx
                EbxAssetEntry newEntry = base.DuplicateAsset(entry, newName, createNew, newType);
                EbxAsset newAsset = App.AssetManager.GetEbx(newEntry);

                // Get the original asset root object data
                EbxAsset asset = App.AssetManager.GetEbx(entry);
                dynamic textureAsset = asset.RootObject;

                // Get the original chunk and res entries
                ResAssetEntry resEntry = App.AssetManager.GetResEntry(textureAsset.Resource);
                Texture texture = App.AssetManager.GetResAs<Texture>(resEntry);
                ChunkAssetEntry chunkEntry = App.AssetManager.GetChunkEntry(texture.ChunkId);

                // Duplicate the chunk
                ChunkAssetEntry newChunkEntry = DuplicateChunk(chunkEntry);

                // Duplicate the res
                ResAssetEntry newResEntry = DuplicateRes(resEntry, newName, ResourceType.Texture);
                ((dynamic)newAsset.RootObject).Resource = newResEntry.ResRid;
                Texture newTexture = App.AssetManager.GetResAs<Texture>(newResEntry);
                newTexture.ChunkId = newChunkEntry.Id;
                newTexture.AssetNameHash = (uint)Utils.HashString(newResEntry.Name, true);

                // Link the newly duplicates ebx, chunk, and res entries together
                newResEntry.LinkAsset(newChunkEntry);
                newEntry.LinkAsset(newResEntry);

                // Modify ebx and res
                App.AssetManager.ModifyEbx(newEntry.Name, newAsset);
                App.AssetManager.ModifyRes(newResEntry.Name, newTexture);

                return newEntry;
            }
        }

        #endregion

        public class DuplicateAssetExtension
        {
            public virtual string AssetType => null;

            public virtual EbxAssetEntry DuplicateAsset(EbxAssetEntry entry, string newName, bool createNew, Type newType)
            {
                EbxAsset asset = App.AssetManager.GetEbx(entry);
                EbxAsset newAsset = null;

                if (createNew)
                {
                    newAsset = new EbxAsset(TypeLibrary.CreateObject(newType.Name));
                }
                else
                {
                    using (EbxBaseWriter writer = EbxBaseWriter.CreateWriter(new MemoryStream(), EbxWriteFlags.DoNotSort))
                    {
                        writer.WriteAsset(asset);
                        byte[] buf = writer.ToByteArray();
                        using (EbxReader reader = EbxReader.CreateReader(new MemoryStream(buf)))
                            newAsset = reader.ReadAsset<EbxAsset>();
                    }
                }

                newAsset.SetFileGuid(Guid.NewGuid());

                dynamic obj = newAsset.RootObject;
                obj.Name = newName;

                AssetClassGuid guid = new AssetClassGuid(Utils.GenerateDeterministicGuid(newAsset.Objects, (Type)obj.GetType(), newAsset.FileGuid), -1);
                obj.SetInstanceGuid(guid);

                EbxAssetEntry newEntry = App.AssetManager.AddEbx(newName, newAsset);

                newEntry.AddedBundles.AddRange(entry.EnumerateBundles());
                newEntry.ModifiedEntry.DependentAssets.AddRange(newAsset.Dependencies);

                return newEntry;
            }
        }

        #endregion

        #region --Chunk and res support--

        public static ChunkAssetEntry DuplicateChunk(ChunkAssetEntry entry, Texture texture = null)
        {
            byte[] random = new byte[16];
            RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider();
            while (true)
            {
                rng.GetBytes(random);

                random[15] |= 1;

                if (App.AssetManager.GetChunkEntry(new Guid(random)) == null)
                {
                    break;
                }
                else
                {
                    App.Logger.Log("Randomised onto old guid: " + random.ToString());
                }
            }
            Guid newGuid;
            using (NativeReader reader = new NativeReader(App.AssetManager.GetChunk(entry)))
            {
                newGuid = App.AssetManager.AddChunk(reader.ReadToEnd(), new Guid(random), texture, entry.EnumerateBundles().ToArray());
            }

            ChunkAssetEntry newEntry = App.AssetManager.GetChunkEntry(newGuid);

            App.Logger.Log(string.Format("Duped chunk {0} to {1}", entry.Name, newGuid));
            return newEntry;
        }

        public static ResAssetEntry DuplicateRes(ResAssetEntry entry, string name, ResourceType resType)
        {
            if (App.AssetManager.GetResEntry(name) == null)
            {
                ResAssetEntry newEntry;
                using (NativeReader reader = new NativeReader(App.AssetManager.GetRes(entry)))
                {
                    newEntry = App.AssetManager.AddRes(name, resType, entry.ResMeta, reader.ReadToEnd(), entry.EnumerateBundles().ToArray());
                }

                App.Logger.Log(string.Format("Duped res {0} to {1}", entry.Name, newEntry.Name));
                return newEntry;
            }
            else
            {
                App.Logger.Log(name + " already has a res files");
                return null;
            }
        }

        #endregion

        #region --Duplicate Character--

        /// <summary>
        /// View > Duplicate Character
        /// Batch-duplicates a hero's kit assets and, optionally, every SoundWaveAsset
        /// that belongs to the reference character, then optionally patches the
        /// VoiceOverLogicAsset so the new character has its own VO flow entries.
        /// Author: SerSavage (v1.0.1.0)
        /// </summary>
        public class DuplicateCharacterMenuExtension : MenuExtension
        {
            public override string TopLevelMenuName => "View";
            public override string SubLevelMenuName => null;
            public override string MenuItemName     => "Duplicate Character";
            public override ImageSource Icon => new ImageSourceConverter()
                .ConvertFromString("pack://application:,,,/FrostyEditor;component/Images/Add.png") as ImageSource;

            public override RelayCommand MenuItemClicked => new RelayCommand((o) =>
            {
                DuplicateCharacterWindow win = new DuplicateCharacterWindow();
                if (win.ShowDialog() == false)
                    return;

                FrostyTaskWindow.Show("Duplicating Character", "", (task) =>
                {
                    if (!MeshVariationDb.IsLoaded)
                        MeshVariationDb.LoadVariations(task);

                    // -- Derive bare character name from the selected kit name --------
                    // e.g. "Kit_Hero_Anakin" → "Anakin"
                    string refKitName  = win.ReferenceCharacter;
                    string newFileName = win.FileName;
                    string refCharName = ExtractCharNameFromKit(refKitName);

                    int duped = 0, skipped = 0;

                    // -- 1. Blueprints / Kit assets ------------------------------------
                    if (win.DuplicateBlueprints)
                    {
                        task.Update("Duplicating blueprints…");
                        DuplicateAssetBatch(refKitName, refCharName, newFileName,
                            win.RootDirectory, win.KitDirectory, ref duped, ref skipped);
                    }

                    // -- 2. Audio / VO SoundWaveAssets ---------------------------------
                    if (win.DuplicateAudio)
                    {
                        task.Update("Duplicating audio assets…");
                        DuplicateCharacterAudio(refCharName, newFileName, ref duped, ref skipped);
                    }

                    // -- 3. Patch VoiceOverLogicAsset ----------------------------------
                    if (win.PatchVoiceOverLogic)
                    {
                        task.Update("Patching VoiceOverLogicAsset…");
                        PatchVoiceOverLogicAsset(refCharName, newFileName);
                    }

                    App.Logger.Log($"[DuplicateCharacter] Done — duplicated: {duped}, skipped: {skipped}");
                });

                App.EditorWindow.DataExplorer.RefreshAll();
            });

            // ── helpers ────────────────────────────────────────────────────────────

            private static string ExtractCharNameFromKit(string kitName)
            {
                if (string.IsNullOrEmpty(kitName)) return kitName;
                string filename = kitName.Contains("/")
                    ? kitName.Substring(kitName.LastIndexOf('/') + 1)
                    : kitName;
                // "Kit_Hero_Anakin" → ["Kit","Hero","Anakin"] → "Anakin"
                string[] parts = filename.Split('_');
                if (parts.Length >= 3 && parts[0].Equals("Kit", StringComparison.OrdinalIgnoreCase))
                    return string.Join("_", parts, 2, parts.Length - 2);
                return filename;
            }

            /// <summary>
            /// Batch-duplicates every EBX whose path contains <paramref name="refKitName"/>.
            /// The new path replaces <paramref name="refCharName"/> with <paramref name="newCharName"/>
            /// and is rooted under rootDir/kitDir when the asset has no mod-folder prefix.
            /// </summary>
            private static void DuplicateAssetBatch(
                string refKitName, string refCharName, string newCharName,
                string rootDir,    string kitDir,
                ref int duped,     ref int skipped)
            {
                var ext = new DuplicateAssetExtension();
                string outBase = (rootDir.Trim('/') + "/" + kitDir.Trim('/')).Trim('/');

                var matching = App.AssetManager.EnumerateEbx()
                    .Where(e => e.Name.IndexOf(refKitName, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();

                foreach (EbxAssetEntry entry in matching)
                {
                    string newName = ReplaceCI(entry.Name, refCharName, newCharName);

                    if (!string.IsNullOrEmpty(outBase) &&
                        !newName.StartsWith(outBase, StringComparison.OrdinalIgnoreCase))
                        newName = outBase.TrimEnd('/') + "/" + newName.TrimStart('/');

                    if (App.AssetManager.GetEbxEntry(newName) != null)
                    {
                        App.Logger.Log("[DupChar] Skipped (exists): " + newName);
                        skipped++;
                        continue;
                    }

                    try
                    {
                        if (ext.DuplicateAsset(entry, newName, false, null) != null)
                        {
                            duped++;
                            App.Logger.Log("[DupChar] Duped: " + entry.Name + " → " + newName);
                        }
                    }
                    catch (Exception ex)
                    {
                        App.Logger.Log($"[DupChar] Failed {entry.Name}: {ex.Message}");
                    }
                }
            }

            /// <summary>
            /// Finds every SoundWaveAsset whose EBX path contains <paramref name="refCharName"/>
            /// and duplicates it (including all audio chunks) under the new character name.
            /// </summary>
            internal static void DuplicateCharacterAudio(
                string refCharName, string newCharName,
                ref int duped,      ref int skipped)
            {
                var ext = new SoundWaveExtension();

                var voAssets = App.AssetManager.EnumerateEbx()
                    .Where(e => TypeLibrary.IsSubClassOf(e.Type, "SoundWaveAsset") &&
                                e.Name.IndexOf(refCharName, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();

                App.Logger.Log($"[DupChar Audio] Found {voAssets.Count} SoundWaveAsset(s) for '{refCharName}'.");

                foreach (EbxAssetEntry entry in voAssets)
                {
                    string newName = ReplaceCI(entry.Name, refCharName, newCharName);

                    if (App.AssetManager.GetEbxEntry(newName) != null)
                    {
                        App.Logger.Log("[DupChar Audio] Skipped (exists): " + newName);
                        skipped++;
                        continue;
                    }

                    try
                    {
                        if (ext.DuplicateAsset(entry, newName, false, null) != null)
                        {
                            duped++;
                            App.Logger.Log("[DupChar Audio] Duped VO: " + entry.Name + " → " + newName);
                        }
                    }
                    catch (Exception ex)
                    {
                        App.Logger.Log($"[DupChar Audio] Failed {entry.Name}: {ex.Message}");
                    }
                }
            }

            /// <summary>
            /// Clones FlowConfig and Group entries inside the hero VoiceOverLogicAsset
            /// that belong to <paramref name="refCharName"/> and renames them for
            /// <paramref name="newCharName"/>.
            /// </summary>
            internal static void PatchVoiceOverLogicAsset(string refCharName, string newCharName)
            {
                EbxAssetEntry logicEntry = App.AssetManager.EnumerateEbx()
                    .FirstOrDefault(e =>
                        TypeLibrary.IsSubClassOf(e.Type, "VoiceOverLogicAsset") &&
                        e.Name.IndexOf("VO_Logic_Hero", StringComparison.OrdinalIgnoreCase) >= 0);

                if (logicEntry == null)
                {
                    App.Logger.Log("[DupChar VO Logic] No VoiceOverLogicAsset found — skipping.");
                    return;
                }

                App.Logger.Log("[DupChar VO Logic] Patching: " + logicEntry.Name);

                EbxAsset logicAsset = App.AssetManager.GetEbx(logicEntry);
                dynamic root        = logicAsset.RootObject;
                int cloned          = 0;

                cloned += CloneNamedListEntries(logicAsset, root, "FlowConfigs", refCharName, newCharName);
                cloned += CloneNamedListEntries(logicAsset, root, "Groups",      refCharName, newCharName);

                if (cloned > 0)
                {
                    App.AssetManager.ModifyEbx(logicEntry.Name, logicAsset);
                    App.Logger.Log($"[DupChar VO Logic] Added {cloned} entries for '{newCharName}'.");
                }
                else
                {
                    App.Logger.Log($"[DupChar VO Logic] No '{refCharName}' entries found to clone.");
                }
            }

            private static int CloneNamedListEntries(
                EbxAsset asset, dynamic root,
                string listPropName,
                string refCharName, string newCharName)
            {
                System.Reflection.PropertyInfo prop =
                    ((object)root).GetType().GetProperty(listPropName);
                if (prop == null) return 0;

                dynamic list = prop.GetValue(root);
                if (list == null) return 0;

                int count = 0;
                var toClone = new List<dynamic>();

                foreach (dynamic item in list)
                {
                    string n = TryGetName(item);
                    if (n != null && n.IndexOf(refCharName, StringComparison.OrdinalIgnoreCase) >= 0)
                        toClone.Add(item);
                }

                foreach (dynamic original in toClone)
                {
                    try
                    {
                        dynamic clone = EbxDeepCloneObject(asset, original);
                        if (clone == null) continue;

                        string oldName = TryGetName(original) ?? "";
                        TrySetName(clone, ReplaceCI(oldName, refCharName, newCharName));

                        AssetClassGuid newGuid = new AssetClassGuid(Guid.NewGuid(), -1);
                        ((object)clone).GetType()
                            .GetMethod("SetInstanceGuid")
                            ?.Invoke(clone, new object[] { newGuid });

                        list.Add(clone);
                        count++;
                        App.Logger.Log($"[DupChar VO Logic] Cloned {listPropName}: {oldName} → {TryGetName(clone)}");
                    }
                    catch (Exception ex)
                    {
                        App.Logger.Log("[DupChar VO Logic] Clone error: " + ex.Message);
                    }
                }

                return count;
            }

            // -- low-level helpers --------------------------------------------------

            private static string ReplaceCI(string input, string oldVal, string newVal)
            {
                if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(oldVal)) return input;
                int idx = input.IndexOf(oldVal, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) return input;
                return input.Substring(0, idx) + newVal + input.Substring(idx + oldVal.Length);
            }

            private static dynamic EbxDeepCloneObject(EbxAsset asset, dynamic original)
            {
                Guid targetGuid = Guid.Empty;
                try
                {
                    AssetClassGuid acg = (AssetClassGuid)((object)original)
                        .GetType().GetProperty("__InstanceGuid")?.GetValue(original);
                    targetGuid = acg.ExportedGuid;
                }
                catch { return null; }

                EbxAsset clone;
                using (EbxBaseWriter writer = EbxBaseWriter.CreateWriter(
                    new MemoryStream(), EbxWriteFlags.DoNotSort))
                {
                    writer.WriteAsset(asset);
                    using (EbxReader reader = EbxReader.CreateReader(
                        new MemoryStream(writer.ToByteArray())))
                        clone = reader.ReadAsset<EbxAsset>();
                }

                foreach (dynamic obj in clone.Objects)
                {
                    try
                    {
                        AssetClassGuid acg = (AssetClassGuid)((object)obj)
                            .GetType().GetProperty("__InstanceGuid")?.GetValue(obj);
                        if (acg.ExportedGuid == targetGuid) return obj;
                    }
                    catch { }
                }
                return null;
            }

            private static string TryGetName(dynamic obj)
            {
                try { return (string)((object)obj).GetType().GetProperty("Name")?.GetValue(obj); }
                catch { return null; }
            }

            private static void TrySetName(dynamic obj, string name)
            {
                try { ((object)obj).GetType().GetProperty("Name")?.SetValue(obj, name); }
                catch { }
            }
        }

        #endregion

        public class DuplicateContextMenuItem : DataExplorerContextMenuExtension
        {
            private Dictionary<string, DuplicateAssetExtension> extensions = new Dictionary<string, DuplicateAssetExtension>();

            public DuplicateContextMenuItem()
            {
                foreach (var type in Assembly.GetExecutingAssembly().GetTypes())
                {
                    if (type.IsSubclassOf(typeof(DuplicateAssetExtension)))
                    {
                        var extension = (DuplicateAssetExtension)Activator.CreateInstance(type);
                        extensions.Add(extension.AssetType, extension);
                    }
                }
                extensions.Add("null", new DuplicateAssetExtension());
            }

            public override string ContextItemName => "Duplicate";

            public override ImageSource Icon => new ImageSourceConverter().ConvertFromString("pack://application:,,,/FrostyEditor;component/Images/Add.png") as ImageSource;

            public override RelayCommand ContextItemClicked => new RelayCommand((o) =>
            {
                EbxAssetEntry entry = App.SelectedAsset as EbxAssetEntry;
                EbxAsset asset = App.AssetManager.GetEbx(entry);

                DuplicateAssetWindow win = new DuplicateAssetWindow(entry);
                if (win.ShowDialog() == false)
                    return;

                string newName = win.SelectedPath + "/" + win.SelectedName;
                newName = newName.Trim('/');

                Type newType = win.SelectedType;
                FrostyTaskWindow.Show("Duplicating asset", "", (task) =>
                {
                    if (!MeshVariationDb.IsLoaded)
                        MeshVariationDb.LoadVariations(task);

                    try
                    {
                        string key = "null";
                        foreach (string typekey in extensions.Keys)
                        {
                            if (TypeLibrary.IsSubClassOf(entry.Type, typekey))
                            {
                                key = typekey;
                                break;
                            }
                        }

                        task.Update("Duplicating asset...");
                        extensions[key].DuplicateAsset(entry, newName, newType != null, newType);
                    }
                    catch (Exception e)
                    {
                        App.Logger.Log($"Failed to duplicate {entry.Name}: {e.Message}");
                    }
                });

                App.EditorWindow.DataExplorer.RefreshAll();
            });
        }
    }
}
