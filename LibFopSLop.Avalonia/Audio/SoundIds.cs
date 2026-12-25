namespace LibFopSLop.Avalonia.Audio
{
    /// <summary>Built-in sound asset ids from the official viewer (llmessage/sound_ids.cpp, newview/llvoavatar.cpp).</summary>
    public static class SoundIds
    {
        /// <summary>
        /// Every id in <c>LLMaterialTable</c>'s collision matrix (llprimitive/llmaterialtable.cpp:195-247), for
        /// <c>isCollisionSound</c> and the EnableCollisionSounds filter.
        /// </summary>
        public static readonly HashSet<Guid> CollisionSounds =
        [
            new("dce5fdd4-afe4-4ea1-822f-dd52cac46b08"), new("51011582-fbca-4580-ae9e-1a5593f094ec"),
            new("68d62208-e257-4d0c-bbe2-20c9ea9760bb"), new("75872e8c-bc39-451b-9b0b-042d7ba36cba"),
            new("6a45ba0b-5775-4ea8-8513-26008a17f873"), new("992a6d1b-8c77-40e0-9495-4098ce539694"),
            new("2de4da5a-faf8-46be-bac6-c4d74f1e5767"), new("6e3fb0f7-6d9c-42ca-b86b-1122ff562d7d"),
            new("14209133-4961-4acc-9649-53fc38ee1667"), new("bc4a4348-cfcc-4e5e-908e-8a52a8915fe6"),
            new("9e5c1297-6eed-40c0-825a-d9bcd86e3193"), new("e534761c-1894-4b61-b20c-658a6fb68157"),
            new("8761f73f-6cf9-4186-8aaa-0948ed002db1"), new("874a26fd-142f-4173-8c5b-890cd846c74d"),
            new("0e24a717-b97e-4b77-9c94-b59a5a88b2da"), new("75cf3ade-9a5b-4c4d-bb35-f9799bda7fb2"),
            new("153c8bf7-fb89-4d89-b263-47e58b1b4774"), new("55c3e0ce-275a-46fa-82ff-e0465f5e8703"),
            new("24babf58-7156-4841-9a3f-761bdbb8e237"), new("aca261d8-e145-4610-9e20-9eff990f2c12"),
            new("0642fba6-5dcf-4d62-8e7b-94dbb529d117"), new("25a863e8-dc42-4e8a-a357-e76422ace9b5"),
            new("9538f37c-456e-4047-81be-6435045608d4"), new("8c0f84c3-9afd-4396-b5f5-9bca2c911c20"),
            new("be582e5d-b123-41a2-a150-454c39e961c8"), new("c70141d4-ba06-41ea-bcbc-35ea81cb8335"),
            new("7d1826f4-24c4-4aac-8c2e-eff45df37783"), new("063c97d3-033a-4e9b-98d8-05c8074922cb"),
        ];

        /// <summary><c>LLVOAvatar::sStepSoundOnLand</c> (llvoavatar.cpp:609).</summary>
        public static readonly Guid StepOnLand = new("e8af4a28-aa83-4310-a7c4-c047e15ea0df");

        /// <summary>UISndSnapshot: a picture was taken (settings.xml:13133).</summary>
        public static readonly Guid UiSnapshot = new("3d09f582-3851-c0e0-f5ba-277ac5c73fb4");

        /// <summary>UISndAlert: a modal alert appears (lltoastalertpanel.cpp:406).</summary>
        public static readonly Guid UiAlert = new("ed124764-705d-d497-167a-182cd9fa2e6c");

        /// <summary>UISndNewIncomingIMSession: a new conversation arrives (llimview.cpp:3385-3392).</summary>
        public static readonly Guid UiNewIncomingImSession = new("67cc2844-00f3-2b3c-b991-6418d01e1bb7");

        /// <summary>UISndChatMention (settings.xml), a message that mentions you.</summary>
        public static readonly Guid UiChatMention = new("03e77cb5-592c-5b33-d271-2e46497c3fb3");

        /// <summary>UISndStartIM: the resident opens an instant message (llavataractions.cpp:214).</summary>
        public static readonly Guid UiStartIm = new("c825dfbc-9827-7e02-6507-3713d18916c1");

        /// <summary>UISndTeleportOut: a teleport starts (llagent.cpp:4084, llviewermessage.cpp:2661).</summary>
        public static readonly Guid UiTeleportOut = new("d7a9a565-a013-2a69-797d-5332baa1a947");

        /// <summary>UISndMoneyChangeUp / Down: the balance moves by more than 50 (llstatusbar.cpp:414-419).</summary>
        public static readonly Guid UiMoneyChangeUp = new("77a018af-098e-c037-51a6-178f05877c6f");

        public static readonly Guid UiMoneyChangeDown = new("104974e3-dfda-428b-99ee-b0d4e748d3a3");

        /// <summary>UISndHealthReductionF / M: health drops by more than 10 (llstatusbar.cpp:458-472).</summary>
        public static readonly Guid UiHealthReductionFemale = new("219c5d93-6c09-31c5-fb3f-c5fe7495c115");

        public static readonly Guid UiHealthReductionMale = new("e057c244-5768-1056-c37e-1537454eeb62");

        /// <summary>UISndRestart: the region restart warning (llviewermessage.cpp:5191).</summary>
        public static readonly Guid UiRestart = new("b92a0f64-7709-8811-40c5-16afd624a45f");

        /// <summary>
        /// The UI sounds <c>init_audio</c> preloads (llvieweraudio.cpp:360-398) that this viewer plays. Null ids are
        /// skipped upstream (UISndObjectRezOut).
        /// </summary>
        public static readonly Guid[] PreloadedUiSounds =
        [
            UiAlert, UiNewIncomingImSession, UiStartIm, UiTeleportOut, UiMoneyChangeUp, UiMoneyChangeDown,
            UiHealthReductionFemale, UiHealthReductionMale, UiRestart, Typing, UiChatMention,
        ];

        /// <summary>UISndTyping (settings.xml), played when an avatar starts ANIM_AGENT_TYPE.</summary>
        public static readonly Guid Typing = new("5e191c7b-8996-9ced-a177-b2ac32bfea06");

        /// <summary><c>LLVOAvatar::sStepSounds</c> by LL_MCODE (stone, metal, glass, wood, flesh, plastic, rubber).</summary>
        public static readonly Guid[] StepSounds =
        [
            new("25a863e8-dc42-4e8a-a357-e76422ace9b5"),
            new("8761f73f-6cf9-4186-8aaa-0948ed002db1"),
            new("2de4da5a-faf8-46be-bac6-c4d74f1e5767"),
            new("7d1826f4-24c4-4aac-8c2e-eff45df37783"),
            new("68d62208-e257-4d0c-bbe2-20c9ea9760bb"),
            new("75cf3ade-9a5b-4c4d-bb35-f9799bda7fb2"),
            new("153c8bf7-fb89-4d89-b263-47e58b1b4774"),
        ];
    }
}
