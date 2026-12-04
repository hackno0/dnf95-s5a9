using System.Text;
using PvfLib;

namespace Pvf90Fusion;

// 龙袍 1~4 期原生 PVF 完整特效构建器（零 DLL 注入，100% 走 95JP 原生引擎）：
// 1. 导入 90 端全部 monster/goblin/cxx_* 资源并注册 56 套城镇骑乘/变身 .mob 到 monster/monster.lst；
// 2. 生成 56 套城镇伴随跟随神兽/光翼/机甲/山海（站街+行走）additionaleffectlist [type] 2（601000..601055）+ 枪剑士1期移动足迹 [type] 3（601056）；
// 3. 拆分二期男女光翼天使伴随（男 50187 / 女 50223），补齐枪剑士 1~4 期副本技能触发变身动画（unique_buff 50218..50221 + apd 30054..30057）；
// 4. 补齐枪剑士 1 期「疾风祸斗(战斗)」8件套（498511105..498511112），并为全部 56 套（448 件）战斗副形态同步写入 effect/ref 特效索引。
internal static class DragonRobePvfBuilder
{
    private const string EmptyAniPath = "character/common/animation/chn_12thrare_effect/cdnf13thauragold_00_empty.ani";
    private const string GunBladerP1FootSrcAni = "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/6f5d930fe2af271884d6bec7.ani";
    private const string DollWarpCloudPath = "character/common/animation/dolleffect/warpcloud.ani";
    private const string InfoBtnPath = "ui/event/informationbuttoninfo.evn";
    private const int StateEffectSetBase = 51000;
    private const int NormalCoatProjectionBase = 498600000;
    private const int BattleCoatProjectionBase = 498601000;
    private const int AdditionalEffectBase = 610000;
    private static readonly string[] StateNames = ["call", "stay", "cancel", "trans_apply", "trans_cancel"];

    internal sealed record Profile(
        int JobId,
        int Period,
        int MonsterId,
        string Slug,
        string DisplayName,
        int UniqueBuffSetId,
        int RefEffectSetId,
        int CompanionAddEffId,
        int[] NormalIds, // slot 0..7: hat, hair, face, coat, pants, shoes, breast, waist
        int[] BattleIds, // slot 0..7: hat, hair, face, coat, pants, shoes, breast, waist
        string StayAni90,
        string MoveAni90);

    internal static readonly Profile[] Profiles =
    [
        new(0, 1, 9170000, "swordman", "鬼雾极龙", 50109, 50176, 601000, [401550200, 401560131, 401570102, 401500166, 401510139, 401540136, 401520115, 401530109], [498511001, 498511002, 498511003, 498511005, 498511007, 498511008, 498511004, 498511006], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/9ea4b44e91ca2cf3d0d718ec.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/abb588d08d448c3b62923f52.ani"),
        new(1, 1, 9170001, "fighter", "爆炎金虎", 50214, 50216, 601001, [402550183, 402560111, 402570076, 402500148, 402510120, 402540120, 402520102, 402530093], [498511089, 498511090, 498511091, 498511093, 498511095, 498511096, 498511092, 498511094], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/e2c007965745deb8eb940c06.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/f456498698444c4d99cf8f93.ani"),
        new(2, 1, 9170002, "gunner", "九霄獬豸", 50112, 50177, 601002, [404550176, 404560106, 404570082, 404500143, 404510118, 404540115, 404520094, 404530088], [498511017, 498511018, 498511019, 498511021, 498511023, 498511024, 498511020, 498511022], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/b9d915bfe4466d64b91a10c7.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/8468eb42fd65a872a4c8a06f.ani"),
        new(3, 1, 9170003, "mage", "幸运三尾猫福灵", 50115, 50178, 601003, [406550189, 406560116, 406570081, 406500153, 406510123, 406540124, 406520106, 406530096], [498511033, 498511034, 498511035, 498511037, 498511039, 498511040, 498511036, 498511038], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/e70899001606fde5e60a5b86.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/8ce971ec2f06659e996ec8c6.ani"),
        new(4, 1, 9170004, "priest", "冰凌羽狰", 50116, 50179, 601004, [408550171, 408560102, 408570082, 408500144, 408510114, 408540111, 408520090, 408530084], [498511049, 498511050, 498511051, 498511053, 498511055, 498511056, 498511052, 498511054], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/65d5b85ca3cc8c759d616478.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/919551f3b740296efc40d635.ani"),
        new(5, 1, 9170005, "at_gunner", "凌霄天鹿", 50113, 50180, 601005, [405550179, 405560107, 405570076, 405500143, 405510116, 405540115, 405520097, 405530088], [498511025, 498511026, 498511027, 498511029, 498511031, 498511032, 498511028, 498511030], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/f44c65fc01582ffd4492e418.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/c2da02598579bafb5ef2a05c.ani"),
        new(6, 1, 9170006, "thief", "幽邃灵龙", 50117, 50181, 601006, [409550180, 409560110, 409570076, 409500148, 409510118, 409540081, 409520099, 409530090], [498511057, 498511058, 498511059, 498511061, 498511063, 498511064, 498511060, 498511062], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/cce17ff99eb4f6347fd17da3.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/dc8f25e3345278794d4f7884.ani"),
        new(7, 1, 9170007, "at_fighter", "禅悟狻猊", 50111, 50182, 601007, [403550175, 403560108, 403570084, 403500144, 403510120, 403540116, 403520095, 403530089], [498511009, 498511010, 498511011, 498511013, 498511015, 498511016, 498511012, 498511014], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/e49aff9e205c0d675c26a55f.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/5c4cc7e11f7c2346c58f73e8.ani"),
        new(8, 1, 9170008, "at_mage", "幻梦墨麒麟", 50114, 50183, 601008, [407550190, 407560122, 407570097, 407500158, 407510134, 407540130, 407520109, 407530103], [498511041, 498511042, 498511043, 498511045, 498511047, 498511048, 498511044, 498511046], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/1fe8cf493532e8796341a7f3.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/e2e3866e9eb8a90d0167cdb3.ani"),
        new(11, 1, 9170011, "at_swordman", "玲珑夫诸", 50110, 50184, 601009, [412550191, 412560117, 412570083, 412500150, 412510124, 412540125, 412520109, 412530101], [498511065, 498511066, 498511067, 498511069, 498511071, 498511072, 498511068, 498511070], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/065df8c38fa4cf7c30d5160b.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/0ec7f51f66f457ef4cf1d56a.ani"),
        new(12, 1, 9170012, "knight", "云洁英招", 50118, 50185, 601010, [413550314, 413560250, 413570225, 413500280, 413510255, 413540255, 413520234, 413530235], [498511073, 498511074, 498511075, 498511077, 498511079, 498511080, 498511076, 498511078], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/06eda81869eecfcf80a8d538.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/892345eb59774fc2bf348aad.ani"),
        new(13, 1, 9170013, "demonic_lancer", "真王黑炎龙", 50119, 50186, 601011, [414550264, 414560215, 414570202, 414500236, 414510221, 414540218, 414520196, 414530205], [498511081, 498511082, 498511083, 498511085, 498511087, 498511088, 498511084, 498511086], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/7b9ab9705109e3adf712c181.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/a8de2a8cf20fe721712be7d3.ani"),
        new(14, 1, 99990, "at_priest", "青丘云狐", 50215, 50217, 601012, [415550243, 415560190, 415570170, 415500208, 415510189, 415540190, 415520177, 415530186], [498511097, 498511098, 498511099, 498511101, 498511103, 498511104, 498511100, 498511102], "monster/goblin/cxx_artifact_national_summon_20261116/p1/sinsuatprieststay_03.ani", "monster/goblin/cxx_artifact_national_summon_20261116/p1/sinsuatpriestsymbol_00.ani"),
        new(15, 1, 9170015, "gun_blader", "疾风祸斗", 50218, 50222, 601013, [416550202, 416560155, 416570146, 416500171, 416510159, 416540157, 416520144, 416530154], [498511105, 498511106, 498511107, 498511108, 498511109, 498511110, 498511111, 498511112], "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/d93697c104b9387fbe667336.ani", "monster/goblin/cxx_artifact_p1_alljobs_20261118/a/14e6a57fcc6898acd256bd48.ani"),

        new(0, 2, 9170512, "swordman_period2", "神圣光翼天使", 50120, 50187, 601014, [401550235, 401560163, 401570127, 401500203, 401510172, 401540172, 401520151, 401530138], [498510001, 498510002, 498510003, 498510005, 498510007, 498510008, 498510004, 498510006], "monster/goblin/cxx_dragon234_20261125/a/434af2b70247e9673709c44e.ani", "monster/goblin/cxx_dragon234_20261125/a/6b3e780914489bb2f20dd8fe.ani"),
        new(1, 2, 9170513, "fighter_period2", "神圣光翼天使", 50123, 50223, 601015, [402550213, 402560139, 402570097, 402500179, 402510149, 402540152, 402520134, 402530118], [498510009, 498510010, 498510011, 498510013, 498510015, 498510016, 498510012, 498510014], "monster/goblin/cxx_dragon234_20261125/a/2a08390fe094fb9153d856fd.ani", "monster/goblin/cxx_dragon234_20261125/a/f95201943890e04d2b371f26.ani"),
        new(2, 2, 9170514, "gunner_period2", "神圣光翼天使", 50124, 50187, 601014, [404550206, 404560134, 404570103, 404500174, 404510147, 404540147, 404520126, 404530113], [498510017, 498510018, 498510019, 498510021, 498510023, 498510024, 498510020, 498510022], "monster/goblin/cxx_dragon234_20261125/a/434af2b70247e9673709c44e.ani", "monster/goblin/cxx_dragon234_20261125/a/6b3e780914489bb2f20dd8fe.ani"),
        new(3, 2, 9170515, "mage_period2", "神圣光翼天使", 50127, 50223, 601015, [406550223, 406560148, 406570106, 406500188, 406510156, 406540160, 406520142, 406530125], [498510025, 498510026, 498510027, 498510029, 498510031, 498510032, 498510028, 498510030], "monster/goblin/cxx_dragon234_20261125/a/2a08390fe094fb9153d856fd.ani", "monster/goblin/cxx_dragon234_20261125/a/f95201943890e04d2b371f26.ani"),
        new(4, 2, 9170516, "priest_period2", "神圣光翼天使", 50128, 50187, 601014, [408550201, 408560130, 408570103, 408500175, 408510143, 408540143, 408520122, 408530109], [498510033, 498510034, 498510035, 498510037, 498510039, 498510040, 498510036, 498510038], "monster/goblin/cxx_dragon234_20261125/a/434af2b70247e9673709c44e.ani", "monster/goblin/cxx_dragon234_20261125/a/6b3e780914489bb2f20dd8fe.ani"),
        new(5, 2, 9170517, "at_gunner_period2", "神圣光翼天使", 50125, 50223, 601015, [405550209, 405560135, 405570097, 405500174, 405510145, 405540147, 405520129, 405530113], [498510041, 498510042, 498510043, 498510045, 498510047, 498510048, 498510044, 498510046], "monster/goblin/cxx_dragon234_20261125/a/2a08390fe094fb9153d856fd.ani", "monster/goblin/cxx_dragon234_20261125/a/f95201943890e04d2b371f26.ani"),
        new(6, 2, 9170518, "thief_period2", "神圣光翼天使", 50130, 50223, 601015, [409550210, 409560138, 409570097, 409500179, 409510147, 409540113, 409520131, 409530115], [498510049, 498510050, 498510051, 498510053, 498510055, 498510056, 498510052, 498510054], "monster/goblin/cxx_dragon234_20261125/a/2a08390fe094fb9153d856fd.ani", "monster/goblin/cxx_dragon234_20261125/a/f95201943890e04d2b371f26.ani"),
        new(7, 2, 9170519, "at_fighter_period2", "神圣光翼天使", 50122, 50187, 601014, [403550206, 403560137, 403570106, 403500176, 403510150, 403540149, 403520128, 403530115], [498510057, 498510058, 498510059, 498510061, 498510063, 498510064, 498510060, 498510062], "monster/goblin/cxx_dragon234_20261125/a/434af2b70247e9673709c44e.ani", "monster/goblin/cxx_dragon234_20261125/a/6b3e780914489bb2f20dd8fe.ani"),
        new(8, 2, 9170520, "at_mage_period2", "神圣光翼天使", 50126, 50187, 601014, [407550220, 407560150, 407570118, 407500189, 407510163, 407540162, 407520141, 407530128], [498510065, 498510066, 498510067, 498510069, 498510071, 498510072, 498510068, 498510070], "monster/goblin/cxx_dragon234_20261125/a/434af2b70247e9673709c44e.ani", "monster/goblin/cxx_dragon234_20261125/a/6b3e780914489bb2f20dd8fe.ani"),
        new(11, 2, 9170523, "at_swordman_period2", "神圣光翼天使", 50121, 50223, 601015, [412550223, 412560147, 412570106, 412500183, 412510155, 412540159, 412520143, 412530128], [498510073, 498510074, 498510075, 498510077, 498510079, 498510080, 498510076, 498510078], "monster/goblin/cxx_dragon234_20261125/a/2a08390fe094fb9153d856fd.ani", "monster/goblin/cxx_dragon234_20261125/a/f95201943890e04d2b371f26.ani"),
        new(12, 2, 9170524, "knight_period2", "神圣光翼天使", 50131, 50223, 601015, [413550346, 413560280, 413570248, 413500313, 413510286, 413540289, 413520268, 413530262], [498510081, 498510082, 498510083, 498510085, 498510087, 498510088, 498510084, 498510086], "monster/goblin/cxx_dragon234_20261125/a/2a08390fe094fb9153d856fd.ani", "monster/goblin/cxx_dragon234_20261125/a/f95201943890e04d2b371f26.ani"),
        new(13, 2, 9170525, "demonic_lancer_period2", "神圣光翼天使", 50132, 50187, 601014, [414550296, 414560245, 414570225, 414500269, 414510252, 414540252, 414520230, 414530232], [498510089, 498510090, 498510091, 498510093, 498510095, 498510096, 498510092, 498510094], "monster/goblin/cxx_dragon234_20261125/a/434af2b70247e9673709c44e.ani", "monster/goblin/cxx_dragon234_20261125/a/6b3e780914489bb2f20dd8fe.ani"),
        new(14, 2, 9170526, "at_priest_period2", "神圣光翼天使", 50129, 50223, 601015, [415550275, 415560220, 415570193, 415500241, 415510220, 415540224, 415520211, 415530213], [498510097, 498510098, 498510099, 498510101, 498510103, 498510104, 498510100, 498510102], "monster/goblin/cxx_dragon234_20261125/a/2a08390fe094fb9153d856fd.ani", "monster/goblin/cxx_dragon234_20261125/a/f95201943890e04d2b371f26.ani"),
        new(15, 2, 9170527, "gun_blader_period2", "神圣光翼天使", 50219, 1014, 601014, [416550234, 416560185, 416570169, 416500204, 416510190, 416540191, 416520178, 416530181], [498510105, 498510106, 498510107, 498510109, 498510110, 498510112, 498510108, 498510111], "monster/goblin/cxx_dragon234_20261125/a/434af2b70247e9673709c44e.ani", "monster/goblin/cxx_dragon234_20261125/a/6b3e780914489bb2f20dd8fe.ani"),

        new(0, 3, 9170768, "swordman_period3", "雷霆怒虎", 50133, 50188, 601028, [401550323, 401560236, 401570197, 401500295, 401510252, 401540253, 401520227, 401530211], [498510113, 498510114, 498510115, 498510117, 498510119, 498510120, 498510116, 498510118], "monster/goblin/cxx_dragon234_20261125/a/f09c7dfd8a90e0984bcbfc6d.ani", "monster/goblin/cxx_dragon234_20261125/a/4daa9c630fa1ae256679df96.ani"),
        new(1, 3, 9170769, "fighter_period3", "天际幻狐", 50136, 50189, 601029, [402550294, 402560204, 402570160, 402500260, 402510224, 402540228, 402520206, 402530185], [498510121, 498510122, 498510123, 498510125, 498510127, 498510128, 498510124, 498510126], "monster/goblin/cxx_dragon234_20261125/a/94fc197cc15ae5bc416517d8.ani", "monster/goblin/cxx_dragon234_20261125/a/e371eeca255a4c6cc82bb57b.ani"),
        new(2, 3, 9170770, "gunner_period3", "浩海潜鲸", 50137, 50190, 601030, [404550293, 404560204, 404570171, 404500260, 404510227, 404540228, 404520203, 404530185], [498510129, 498510130, 498510131, 498510133, 498510135, 498510136, 498510132, 498510134], "monster/goblin/cxx_dragon234_20261125/a/677c0146241e6a8ce984b240.ani", "monster/goblin/cxx_dragon234_20261125/a/b86d0fab7c3523bf3e175312.ani"),
        new(3, 3, 9170771, "mage_period3", "嫣粉茕兔", 50140, 50191, 601031, [406550309, 406560215, 406570170, 406500271, 406510233, 406540238, 406520215, 406530193], [498510137, 498510138, 498510139, 498510141, 498510143, 498510144, 498510140, 498510142], "monster/goblin/cxx_dragon234_20261125/a/b1da922bd561a8e6e09bf2eb.ani", "monster/goblin/cxx_dragon234_20261125/a/6617fa6f2d8f056a3b21299a.ani"),
        new(4, 3, 9170772, "priest_period3", "岩骸钢魂", 50141, 50192, 601032, [408550284, 408560197, 408570169, 408500258, 408510220, 408540221, 408520196, 408530178], [498510145, 498510146, 498510147, 498510149, 498510151, 498510152, 498510148, 498510150], "monster/goblin/cxx_dragon234_20261125/a/23dac1f835f03144be39152d.ani", "monster/goblin/cxx_dragon234_20261125/a/59f67e839e0f34b0dd7de9b8.ani"),
        new(5, 3, 9170773, "at_gunner_period3", "辉羽天鹅", 50138, 50193, 601033, [405550291, 405560200, 405570160, 405500255, 405510220, 405540223, 405520201, 405530180], [498510153, 498510154, 498510155, 498510157, 498510159, 498510160, 498510156, 498510158], "monster/goblin/cxx_dragon234_20261125/a/daa0816e7160a6c1c13c745f.ani", "monster/goblin/cxx_dragon234_20261125/a/b43983012606a3c12d3f098d.ani"),
        new(6, 3, 9170774, "thief_period3", "暗影之蝎", 50143, 50194, 601034, [409550292, 409560203, 409570160, 409500260, 409510222, 409540189, 409520204, 409530182], [498510161, 498510162, 498510163, 498510165, 498510167, 498510168, 498510164, 498510166], "monster/goblin/cxx_dragon234_20261125/a/3738a2fecf023e762e610dd2.ani", "monster/goblin/cxx_dragon234_20261125/a/33a434bc2b25fc65a4b958db.ani"),
        new(7, 3, 9170775, "at_fighter_period3", "灾厄之炎", 50135, 50195, 601035, [403550287, 403560202, 403570169, 403500257, 403510225, 403540225, 403520200, 403530182], [498510169, 498510170, 498510171, 498510173, 498510175, 498510176, 498510172, 498510174], "monster/goblin/cxx_dragon234_20261125/a/baaeb3b6804c7642180808b1.ani", "monster/goblin/cxx_dragon234_20261125/a/cf6f890d33ace85777d8616d.ani"),
        new(8, 3, 9170776, "at_mage_period3", "跃动灵猫", 50139, 50196, 601036, [407550302, 407560216, 407570182, 407500272, 407510239, 407540239, 407520214, 407530197], [498510177, 498510178, 498510179, 498510181, 498510183, 498510184, 498510180, 498510182], "monster/goblin/cxx_dragon234_20261125/a/9f26d40e38e24809109a122d.ani", "monster/goblin/cxx_dragon234_20261125/a/b0db7f9c4292e6b47514f760.ani"),
        new(11, 3, 9170779, "at_swordman_period3", "破风女神", 50134, 50197, 601037, [412550318, 412560226, 412570182, 412500277, 412510243, 412540248, 412520229, 412530208], [498510185, 498510186, 498510187, 498510189, 498510191, 498510192, 498510188, 498510190], "monster/goblin/cxx_dragon234_20261125/a/69f2a4f662db7d1950adf9f5.ani", "monster/goblin/cxx_dragon234_20261125/a/f514fff31ab7434f17d0cbd4.ani"),
        new(12, 3, 9170780, "knight_period3", "烟霞逢鹿", 50144, 50198, 601038, [413550427, 413560345, 413570311, 413500394, 413510361, 413540365, 413520341, 413530329], [498510193, 498510194, 498510195, 498510197, 498510199, 498510200, 498510196, 498510198], "monster/goblin/cxx_dragon234_20261125/a/aef05c190385b7aec5b0978e.ani", "monster/goblin/cxx_dragon234_20261125/a/7babdac527e4289ed7b37d01.ani"),
        new(13, 3, 9170781, "demonic_lancer_period3", "不灭魔龙", 50145, 50199, 601039, [414550373, 414560306, 414570284, 414500346, 414510323, 414540324, 414520298, 414530295], [498510201, 498510202, 498510203, 498510205, 498510207, 498510208, 498510204, 498510206], "monster/goblin/cxx_dragon234_20261125/a/f9702549fb9fae84f0c0a935.ani", "monster/goblin/cxx_dragon234_20261125/a/b22f20bde281c425cd9b3a29.ani"),
        new(14, 3, 9170782, "at_priest_period3", "云端漫步者", 50142, 50200, 601040, [415550354, 415560283, 415570254, 415500320, 415510293, 415540298, 415520281, 415530278], [498510209, 498510210, 498510211, 498510213, 498510215, 498510216, 498510212, 498510214], "monster/goblin/cxx_dragon234_20261125/a/36109e64d13aaf062ef8478e.ani", "monster/goblin/cxx_dragon234_20261125/a/53d371cae8be3914b31ff14c.ani"),
        new(15, 3, 9170783, "gun_blader_period3", "猎杀之夜", 50220, 1044, 601041, [416550311, 416560246, 416570229, 416500277, 416510261, 416540263, 416520246, 416530245], [498510217, 498510218, 498510219, 498510221, 498510222, 498510224, 498510220, 498510223], "monster/goblin/cxx_dragon234_20261125/a/387fd65af92dbadfffe969e4.ani", "monster/goblin/cxx_dragon234_20261125/a/817675ad1469b5a27b0590b9.ani"),

        new(0, 4, 9171024, "swordman_period4", "刑天战焰", 50146, 50201, 601042, [401550635, 401560488, 401570460, 401500576, 401510512, 401540521, 401520494, 401530470], [498510225, 498510226, 498510227, 498510229, 498510231, 498510232, 498510228, 498510230], "monster/goblin/cxx_dragon234_20261125/a/23a0a4ba605e540efd284930.ani", "monster/goblin/cxx_dragon234_20261125/a/23a0a4ba605e540efd284930.ani"),
        new(1, 4, 9171025, "fighter_period4", "龙首荒古", 50149, 50202, 601043, [402550578, 402560431, 402570393, 402500511, 402510459, 402540465, 402520462, 402530419], [498510233, 498510234, 498510235, 498510237, 498510239, 498510240, 498510236, 498510238], "monster/goblin/cxx_dragon234_20261125/a/b411ac595983f19250459f9f.ani", "monster/goblin/cxx_dragon234_20261125/a/b411ac595983f19250459f9f.ani"),
        new(2, 4, 9171026, "gunner_period4", "帝江丹翎", 50150, 50203, 601044, [404550591, 404560444, 404570422, 404500524, 404510475, 404540484, 404520463, 404530432], [498510241, 498510242, 498510243, 498510245, 498510247, 498510248, 498510244, 498510246], "monster/goblin/cxx_dragon234_20261125/a/55dc164af51312d55c6d921e.ani", "monster/goblin/cxx_dragon234_20261125/a/55dc164af51312d55c6d921e.ani"),
        new(3, 4, 9171027, "mage_period4", "讙狸呦鸣", 50153, 50204, 601045, [406550623, 406560463, 406570424, 406500543, 406510489, 406540496, 406520492, 406530448], [498510249, 498510250, 498510251, 498510253, 498510255, 498510256, 498510252, 498510254], "monster/goblin/cxx_dragon234_20261125/a/a3f857401e42d5d893a4ae8f.ani", "monster/goblin/cxx_dragon234_20261125/a/a3f857401e42d5d893a4ae8f.ani"),
        new(4, 4, 9171028, "priest_period4", "灵鹿听涛", 50154, 50205, 601046, [408550563, 408560421, 408570404, 408500506, 408510452, 408540461, 408520439, 408530409], [498510257, 498510258, 498510259, 498510261, 498510263, 498510264, 498510260, 498510262], "monster/goblin/cxx_dragon234_20261125/a/2535975e27a8ad07b5039bbe.ani", "monster/goblin/cxx_dragon234_20261125/a/2535975e27a8ad07b5039bbe.ani"),
        new(5, 4, 9171029, "at_gunner_period4", "武罗岫玉", 50151, 50206, 601047, [405550607, 405560458, 405570425, 405500537, 405510486, 405540491, 405520489, 405530445], [498510265, 498510266, 498510267, 498510269, 498510271, 498510272, 498510268, 498510270], "monster/goblin/cxx_dragon234_20261125/a/f268caddd077eb4115486baa.ani", "monster/goblin/cxx_dragon234_20261125/a/f268caddd077eb4115486baa.ani"),
        new(6, 4, 9171030, "thief_period4", "陵鱼鲛绡", 50156, 50207, 601048, [409550569, 409560427, 409570390, 409500505, 409510454, 409540420, 409520454, 409530410], [498510273, 498510274, 498510275, 498510277, 498510279, 498510280, 498510276, 498510278], "monster/goblin/cxx_dragon234_20261125/a/3acbd0794cb39db2477a41f2.ani", "monster/goblin/cxx_dragon234_20261125/a/3acbd0794cb39db2477a41f2.ani"),
        new(7, 4, 9171031, "at_fighter_period4", "狌狌灵韵", 50148, 50208, 601049, [403550563, 403560422, 403570400, 403500502, 403510457, 403540462, 403520436, 403530406], [498510281, 498510282, 498510283, 498510285, 498510287, 498510288, 498510284, 498510286], "monster/goblin/cxx_dragon234_20261125/a/7d833a8ac8ac1aa0df77cabc.ani", "monster/goblin/cxx_dragon234_20261125/a/7d833a8ac8ac1aa0df77cabc.ani"),
        new(8, 4, 9171032, "at_mage_period4", "猲狙啸月", 50152, 50209, 601050, [407550590, 407560451, 407570428, 407500528, 407510482, 407540487, 407520465, 407530436], [498510289, 498510290, 498510291, 498510293, 498510295, 498510296, 498510292, 498510294], "monster/goblin/cxx_dragon234_20261125/a/24b0c1e392db17b484c45896.ani", "monster/goblin/cxx_dragon234_20261125/a/24b0c1e392db17b484c45896.ani"),
        new(11, 4, 9171035, "at_swordman_period4", "九凤绛羽", 50147, 50210, 601051, [412550613, 412560467, 412570429, 412500539, 412510492, 412540496, 412520496, 412530453], [498510297, 498510298, 498510299, 498510301, 498510303, 498510304, 498510300, 498510302], "monster/goblin/cxx_dragon234_20261125/a/42272c288621b3a84902fb71.ani", "monster/goblin/cxx_dragon234_20261125/a/42272c288621b3a84902fb71.ani"),
        new(12, 4, 9171036, "knight_period4", "雨师凌波", 50157, 50211, 601052, [413550707, 413560572, 413570544, 413500642, 413510596, 413540599, 413520594, 413530560], [498510305, 498510306, 498510307, 498510309, 498510311, 498510312, 498510308, 498510310], "monster/goblin/cxx_dragon234_20261125/a/dc8e3e3fe86b65717eff6482.ani", "monster/goblin/cxx_dragon234_20261125/a/dc8e3e3fe86b65717eff6482.ani"),
        new(13, 4, 9171037, "demonic_lancer_period4", "天狗噬渊", 50158, 50212, 601053, [414550655, 414560536, 414570525, 414500597, 414510561, 414540563, 414520544, 414530529], [498510313, 498510314, 498510315, 498510317, 498510319, 498510320, 498510316, 498510318], "monster/goblin/cxx_dragon234_20261125/a/4a65a58801e9f7daf9c071df.ani", "monster/goblin/cxx_dragon234_20261125/a/4a65a58801e9f7daf9c071df.ani"),
        new(14, 4, 9171038, "at_priest_period4", "九尾绮灵", 50155, 50213, 601054, [415550645, 415560521, 415570498, 415500579, 415510539, 415540543, 415520545, 415530516], [498510321, 498510322, 498510323, 498510325, 498510327, 498510328, 498510324, 498510326], "monster/goblin/cxx_dragon234_20261125/a/e8b09e1c417b0ce4d1e43caf.ani", "monster/goblin/cxx_dragon234_20261125/a/e8b09e1c417b0ce4d1e43caf.ani"),
        new(15, 4, 9171039, "gun_blader_period4", "陆吾青岚", 50221, 40060, 601055, [416550603, 416560485, 416570479, 416500537, 416510508, 416540515, 416520498, 416530485], [498510329, 498510330, 498510331, 498510333, 498510334, 498510336, 498510332, 498510335], "monster/goblin/cxx_dragon234_20261125/a/a4e5401d1c99a13a5071fa21.ani", "monster/goblin/cxx_dragon234_20261125/a/a4e5401d1c99a13a5071fa21.ani"),
    ];

    private static readonly string[] AvatarPartTags =
    [
        "[hat avatar]", "[hair avatar]", "[face avatar]", "[breast avatar]",
        "[coat avatar]", "[pants avatar]", "[waist avatar]", "[shoes avatar]"
    ];

    public static void Apply(
        PvfArchive p90,
        PvfArchive p95,
        Dictionary<int, string> equ90,
        Dictionary<int, string> equ95,
        List<(int Id, string RelPath)> addedAppendages,
        List<(int Id, string RelPath)> addedEquipments,
        ProtectedPvfWriter.StringPoolBuilder pool,
        Action<string, byte[], int> putFile,
        Func<string, byte[]?> getPendingBytes,
        List<object> actions)
    {
        // 1. 注册 56 套城镇骑乘/变身 .mob 到 monster/monster.lst
        var mob90 = FusionAudit.ParseLst(p90, "monster/monster.lst");
        var mob95 = FusionAudit.ParseLst(p95, "monster/monster.lst");
        var addedMobs = new List<(int Id, string RelPath)>();
        foreach (var prof in Profiles)
        {
            if (mob95.ContainsKey(prof.MonsterId)) continue;
            if (!mob90.TryGetValue(prof.MonsterId, out string? relPath))
                throw new InvalidDataException($"90 monster.lst 缺少龙袍骑乘怪 ID={prof.MonsterId} ({prof.Slug})");
            addedMobs.Add((prof.MonsterId, relPath));
        }
        if (addedMobs.Count > 0)
        {
            putFile("monster/monster.lst",
                FusionAudit.BuildLstWithAppendedEntries(p95, "monster/monster.lst", addedMobs, pool), 1);
        }

        // 2. 清理旧版伴随特效并仅保留枪剑士 1 期移动粒子足迹 (addEff 601056)
        byte[] aeBase = getPendingBytes("etc/additionaleffectlist.etc") ?? p95.ReadRaw("etc/additionaleffectlist.etc");
        var aeTokens = ReadTokensFromRaw(aeBase);
        const int gunBladerP1FootAddEffId = 601056;
        const string gunBladerP1FootDst = "uniquebeast/cxx_companion/p1/gun_blader_foot.ani";
        MirrorAni(p90, GunBladerP1FootSrcAni, gunBladerP1FootDst, pool, putFile);
        AppendAdditionalEffectType3(aeTokens, gunBladerP1FootAddEffId, gunBladerP1FootDst, pool);
        putFile("etc/additionaleffectlist.etc", FusionBuilder.SerializeTokensPublic(aeTokens), 1);

        // 3. 补齐枪剑士 1~4 期副本 61+ 技能变身动画 (unique_buff 50218..50221 + apd 30054..30057)
        (int SetId, int ApdId, string AniPath, int Duration)[] gbBuffs =
        [
            (50218, 30054, "../../uniquebeast/dungeonbuff115/gun_blader1st/layer_00.ani", 2200),
            (50219, 30055, "../../monster/goblin/cxx_dragon234_20261125/p2/gun_blader/buff/layer_00.ani", 2000),
            (50220, 30056, "../../monster/goblin/cxx_dragon234_20261125/p3/gun_blader/buff/layer_00.ani", 1800),
            (50221, 30057, "../../monster/goblin/cxx_dragon234_20261125/p4/gun_blader/buff/layer_00.ani", 2000)
        ];
        int[] gbSkills = [62, 46, 24, 88];
        foreach (var (setId, apdId, aniPath, duration) in gbBuffs)
        {
            string apdRel = $"95jp_avatar_visual/unique_buff_{apdId}.apd";
            string relNoPrefix = aniPath.StartsWith("../../", StringComparison.Ordinal) ? aniPath[6..] : aniPath;
            putFile("appendage/" + apdRel, BuildUniqueBuffApd([(relNoPrefix, 1)], duration, pool), 1);
            addedAppendages.Add((apdId, apdRel));

            string equRel = $"character/partset/95jp_visual/unique_buff_{setId}.equ";
            putFile("equipment/" + equRel, BuildGunBladerUniqueBuffEqu(gbSkills, apdId, duration, pool), 1);
        }

        // 4. 创建 50222 (枪剑1期足迹) 与 50223 (女二期原足迹)，并更新 etc/equipmenteffectset.etc
        putFile("equipment/character/partset/95jp_visual/type3_50222.equ",
            BuildType3PartSetEqu([gunBladerP1FootAddEffId], pool), 1);
        putFile("equipment/character/partset/95jp_visual/type3_50223.equ",
            BuildType3PartSetEqu([248], pool), 1);

        byte[] eesBase = getPendingBytes("etc/equipmenteffectset.etc") ?? p95.ReadRaw("etc/equipmenteffectset.etc");
        var eesTokens = ReadTokensFromRaw(eesBase);
        (int Id, string RelPath)[] newEffectSets =
        [
            (50218, "character/partset/95jp_visual/unique_buff_50218.equ"),
            (50219, "character/partset/95jp_visual/unique_buff_50219.equ"),
            (50220, "character/partset/95jp_visual/unique_buff_50220.equ"),
            (50221, "character/partset/95jp_visual/unique_buff_50221.equ"),
            (50222, "character/partset/95jp_visual/type3_50222.equ"),
            (50223, "character/partset/95jp_visual/type3_50223.equ"),
        ];
        foreach (var (id, rel) in newEffectSets)
            AppendEquipmentEffectSetBlock(eesTokens, id, rel, pool);
        putFile("etc/equipmenteffectset.etc", FusionBuilder.SerializeTokensPublic(eesTokens), 1);

        // 5. 生成枪剑士 1 期「疾风祸斗(战斗)」8 件套 (498511105..498511112) 并升级枪剑士 1~4 期与女二期常规龙袍
        var gbP1 = Profiles.Single(p => p.JobId == 15 && p.Period == 1);
        for (int slot = 0; slot < 8; slot++)
        {
            int normalId = gbP1.NormalIds[slot];
            int battleId = gbP1.BattleIds[slot];
            string normalFull = PvfArchive.NormalizePath("equipment/" + equ90[normalId]);
            var normalToks = ReadTokensFromRaw(getPendingBytes(normalFull) ?? FusionAudit.RemapTokens(p90, normalFull, pool));

            PatchAvatarTags(normalToks, p95, pool,
                grade: 4, rarity: 3, partSetIndex: 4,
                effPartSet: gbP1.UniqueBuffSetId, refEffPartSet: gbP1.RefEffectSetId);
            putFile(normalFull, FusionBuilder.SerializeTokensPublic(normalToks), 1);

            var battleToks = new List<(byte Type, int Value)>(normalToks);
            int battleVar = slot == 6 ? 952 : 951;
            PatchBattleCloneTags(battleToks, p95, pool, battleVar);
            string battleRel = $"95jp_battle_outfits/{battleId}.equ";
            putFile("equipment/" + battleRel, FusionBuilder.SerializeTokensPublic(battleToks), 1);
            addedEquipments.Add((battleId, battleRel));
        }

        foreach (var prof in Profiles.Where(p => p.JobId == 15 && p.Period >= 2))
        {
            foreach (int nid in prof.NormalIds)
            {
                string full = PvfArchive.NormalizePath("equipment/" + equ95[nid]);
                var toks = ReadTokensFromRaw(getPendingBytes(full) ?? p95.ReadRaw(full));
                PatchAvatarTags(toks, p95, pool,
                    grade: null, rarity: null, partSetIndex: null,
                    effPartSet: prof.UniqueBuffSetId, refEffPartSet: prof.RefEffectSetId);
                putFile(full, FusionBuilder.SerializeTokensPublic(toks), 1);
            }
        }

        foreach (var prof in Profiles.Where(p => p.Period == 2 && p.RefEffectSetId == 50223))
        {
            foreach (int nid in prof.NormalIds)
            {
                string full = PvfArchive.NormalizePath("equipment/" + equ95[nid]);
                var toks = ReadTokensFromRaw(getPendingBytes(full) ?? p95.ReadRaw(full));
                PatchAvatarTags(toks, p95, pool,
                    grade: null, rarity: null, partSetIndex: null,
                    effPartSet: prof.UniqueBuffSetId, refEffPartSet: prof.RefEffectSetId);
                putFile(full, FusionBuilder.SerializeTokensPublic(toks), 1);
            }
        }

        // 6. 为既有 55 套（440 件）95JP 战斗副形态同步挂载 [effect part set index] 与 [reference effect part set index]
        int patchedBattlePieces = 0;
        foreach (var prof in Profiles)
        {
            if (prof.JobId == 15 && prof.Period == 1) continue;
            foreach (int bid in prof.BattleIds)
            {
                string full = PvfArchive.NormalizePath("equipment/" + equ95[bid]);
                var toks = ReadTokensFromRaw(getPendingBytes(full) ?? p95.ReadRaw(full));
                PatchAvatarTags(toks, p95, pool,
                    grade: null, rarity: null, partSetIndex: null,
                    effPartSet: prof.UniqueBuffSetId, refEffPartSet: prof.RefEffectSetId);
                putFile(full, FusionBuilder.SerializeTokensPublic(toks), 1);
                patchedBattlePieces++;
            }
        }

        // 7. 同步应用 v4 城镇 HUD + 去紫烟 + 5 态原生 1~4 期特效 + 560 上衣投影克隆 + 90 满级成长奖励
        var equMerged = new Dictionary<int, string>(equ95);
        foreach (var (id, rel) in addedEquipments) equMerged[id] = rel;
        var summary = ApplyDragonHudAndEffectsCore(p95, equMerged, pool, putFile, getPendingBytes, addedEquipments);
        PatchStarterQuestAndCapsules(p95, p90, pool, putFile, getPendingBytes);

        actions.Add(new
        {
            group = "dragon-robe-v4",
            addedTownMobs = addedMobs.Count,
            addedGunBladerBuffs = gbBuffs.Length,
            addedGunBladerP1BattlePieces = 8,
            patchedBattlePieces,
            v4Effects = summary.AddedAdditionalEffects,
            v4PartSets = summary.AddedPartSets,
            v4ProjectedCoats = summary.AddedCoatClones,
            fixedWhiteMono = summary.FixedWhiteMonochrome,
            upgradedBattleApds = summary.UpgradedBattleApds
        });
    }

    public static void PatchDragonHud(string srcPvfPath, string outPvfPath, string? pvf90Path = null)
    {
        if (Path.GetFullPath(srcPvfPath).Equals(Path.GetFullPath(outPvfPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("源 PVF 与目标输出 PVF 不能为同一文件");

        string? outDir = Path.GetDirectoryName(Path.GetFullPath(outPvfPath));
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        Console.WriteLine($"[PatchDragonHud] Reading source PVF: {srcPvfPath}");
        byte[] srcBytes = File.ReadAllBytes(srcPvfPath);
        using var srcArchive = PvfArchive.Open(srcPvfPath, new PvfReadOptions { ChunkCacheBytes = 64 * 1024 * 1024, TextCacheBytes = 0 });
        using var p90Archive = !string.IsNullOrWhiteSpace(pvf90Path) && File.Exists(pvf90Path)
            ? PvfArchive.Open(pvf90Path, new PvfReadOptions { ChunkCacheBytes = 64 * 1024 * 1024, TextCacheBytes = 0 })
            : null;
        var writer = new ProtectedPvfWriter(srcBytes);
        var pool = writer.CreateStringPoolBuilder();

        var replacements = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var appends = new List<ProtectedPvfWriter.AppendEntry>();
        var appendedIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void PutFile(string normPath, byte[] raw, int dataType = 1)
        {
            normPath = PvfArchive.NormalizePath(normPath);
            if (writer.ContainsPath(normPath))
            {
                replacements[normPath] = raw;
            }
            else if (appendedIndex.TryGetValue(normPath, out int existingIdx))
            {
                appends[existingIdx] = new(normPath, raw, dataType);
            }
            else
            {
                appendedIndex[normPath] = appends.Count;
                appends.Add(new(normPath, raw, dataType));
            }
        }

        byte[]? GetPendingBytes(string normPath)
        {
            normPath = PvfArchive.NormalizePath(normPath);
            if (replacements.TryGetValue(normPath, out var rep)) return rep;
            if (appendedIndex.TryGetValue(normPath, out int idx)) return appends[idx].Data;
            return null;
        }

        var equLst = FusionAudit.ParseLst(srcArchive, "equipment/equipment.lst");
        var coatClones = new List<(int Id, string RelPath)>();
        var summary = ApplyDragonHudAndEffectsCore(srcArchive, equLst, pool, PutFile, GetPendingBytes, coatClones);
        var qstStats = PatchStarterQuestAndCapsules(srcArchive, p90Archive, pool, PutFile, GetPendingBytes);

        // 幂等写入 equipment/equipment.lst（剔除任何历史 498600000..498601999 项后追加最新 560 项）
        byte[] updatedEquLst = BuildEquipmentLstWithClones(srcArchive, coatClones, pool);
        PutFile("equipment/equipment.lst", updatedEquLst, 1);

        Console.WriteLine($"[PatchDragonHud] Building output PVF ({replacements.Count} replaced, {appends.Count} appended)...");
        Console.WriteLine($"  EVN1186={summary.PatchedEvn}, WarpCloud={summary.ReplacedWarpCloud}, StrippedType3={summary.StrippedType3Files}, AddedEffects={summary.AddedAdditionalEffects}, PartSets={summary.AddedPartSets}, CoatClones={summary.AddedCoatClones}, FixedWhiteMono={summary.FixedWhiteMonochrome}, UpgradedBattleApds={summary.UpgradedBattleApds}, Quest3145={qstStats.PatchedQuest}, Box10089766={qstStats.ImportedBox}, Capsule95={qstStats.PatchedCapsule}");

        byte[] result = writer.Build(replacements, appends, pool);
        string tmpOut = outPvfPath + ".tmp";
        File.WriteAllBytes(tmpOut, result);
        File.Move(tmpOut, outPvfPath, true);
        Console.WriteLine($"[PatchDragonHud] Wrote {outPvfPath} ({result.Length:N0} bytes)");
    }

    private sealed record DragonHudSummary(
        bool PatchedEvn,
        bool ReplacedWarpCloud,
        int StrippedType3Files,
        int AddedAdditionalEffects,
        int AddedPartSets,
        int AddedCoatClones,
        int FixedWhiteMonochrome,
        int UpgradedBattleApds);

    private static DragonHudSummary ApplyDragonHudAndEffectsCore(
        PvfArchive srcArchive,
        IReadOnlyDictionary<int, string> equLst,
        ProtectedPvfWriter.StringPoolBuilder pool,
        Action<string, byte[], int> putFile,
        Func<string, byte[]?> getPendingBytes,
        List<(int Id, string RelPath)> addedEquipments)
    {
        if (DragonRobeCatalogData.Profiles.Length != Profiles.Length)
            throw new InvalidOperationException("DragonRobeCatalogData 与 Profiles 数量不一致");
        for (int i = 0; i < Profiles.Length; i++)
        {
            var cat = DragonRobeCatalogData.Profiles[i];
            if (cat.Index != i || cat.JobId != Profiles[i].JobId || cat.Period != Profiles[i].Period ||
                (int)cat.MonsterId != Profiles[i].MonsterId)
                throw new InvalidOperationException($"Profile #{i} 与 DragonRobeCatalogData 对齐校验失败");
        }

        // A. Patch ui/event/informationbuttoninfo.evn [id] 1186 -> 幸运水果机 (chn / frame 637 / event 2490 / [room list])
        byte[] evnRaw = getPendingBytes(InfoBtnPath) ?? srcArchive.ReadRaw(InfoBtnPath);
        byte[] patchedEvn = PatchFruitEventButton(srcArchive, ReadTokensFromRaw(evnRaw), pool);
        putFile(InfoBtnPath, patchedEvn, 1);

        // B. Replace character/common/animation/dolleffect/warpcloud.ani ONLY with 1-frame empty ani
        putFile(DollWarpCloudPath, BuildEmptyTransparentAni(pool), 1);

        // C. 解析 etc/equipmenteffectset.etc 并剥离 type3_* / gun_type3_* 中的旧伴随 601000..601055，记录每套原足迹 ID
        byte[] eesRaw = getPendingBytes("etc/equipmenteffectset.etc") ?? srcArchive.ReadRaw("etc/equipmenteffectset.etc");
        var eesTokens = ReadTokensFromRaw(eesRaw);
        var eesIdToRel = new Dictionary<int, string>();
        for (int i = 0; i + 2 < eesTokens.Count; i++)
        {
            if (eesTokens[i].Type == 3 &&
                string.Equals(ResolveFromPoolOrArchive(eesTokens[i].Value, srcArchive, pool), "[effect equipment part set]", StringComparison.OrdinalIgnoreCase) &&
                eesTokens[i + 1].Type == 0 && eesTokens[i + 2].Type is 6 or 8)
            {
                eesIdToRel[eesTokens[i + 1].Value] = ResolveFromPoolOrArchive(eesTokens[i + 2].Value, srcArchive, pool);
            }
        }

        // 先确定所有需要剥离的 type3 文件（包含全部 Profile.RefEffectSetId 对应文件以及 95jp_visual/type3_*.equ / gun_type3_*.equ）
        var type3Paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var prof in Profiles)
        {
            if (eesIdToRel.TryGetValue(prof.RefEffectSetId, out string? rel))
                type3Paths.Add(PvfArchive.NormalizePath("equipment/" + rel));
        }
        foreach (var f in srcArchive.Files)
        {
            if (f.Path.StartsWith("equipment/character/partset/95jp_visual/type3_", StringComparison.OrdinalIgnoreCase) ||
                f.Path.StartsWith("equipment/character/partset/95jp_visual/gun_type3_", StringComparison.OrdinalIgnoreCase))
            {
                type3Paths.Add(f.Path);
            }
        }

        int strippedType3 = 0;
        var remainingEffectsByPartPath = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (string partPath in type3Paths)
        {
            byte[]? raw = getPendingBytes(partPath) ?? (srcArchive.Contains(partPath) ? srcArchive.ReadRaw(partPath) : null);
            if (raw is null) continue;
            var (strippedBytes, keptIds, removedAny) = StripLegacyCompanionFromPartSet(srcArchive, raw, pool);
            remainingEffectsByPartPath[partPath] = keptIds;
            if (removedAny)
            {
                putFile(partPath, strippedBytes, 1);
                strippedType3++;
            }
        }

        // 记录每个 Profile 原始保留的足迹等特效 ID（不包含 601000..601055）
        var footprintsByProfile = new List<int>[Profiles.Length];
        for (int idx = 0; idx < Profiles.Length; idx++)
        {
            var fp = new List<int>();
            if (eesIdToRel.TryGetValue(Profiles[idx].RefEffectSetId, out string? rel))
            {
                string partPath = PvfArchive.NormalizePath("equipment/" + rel);
                if (remainingEffectsByPartPath.TryGetValue(partPath, out var kept))
                    fp.AddRange(kept);
            }
            footprintsByProfile[idx] = fp;
        }

        // D. 清理 etc/additionaleffectlist.etc 中的 601000..601055（及旧 610000..619999），并写入 5 态真实 1~4 期特效
        byte[] aeRaw = getPendingBytes("etc/additionaleffectlist.etc") ?? srcArchive.ReadRaw("etc/additionaleffectlist.etc");
        var aeTokens = StripAdditionalEffectsRange(srcArchive, ReadTokensFromRaw(aeRaw), pool,
            id => (id >= 601000 && id <= 601055) || (id >= 610000 && id <= 619999),
            out var existingAeIds);

        int nextAeId = AdditionalEffectBase;
        var stateEffIds = new List<int>[Profiles.Length][];
        int addedEffects = 0;

        int AllocAeId()
        {
            while (existingAeIds.Contains(nextAeId)) nextAeId++;
            int id = nextAeId++;
            existingAeIds.Add(id);
            addedEffects++;
            return id;
        }

        for (int idx = 0; idx < Profiles.Length; idx++)
        {
            var cat = DragonRobeCatalogData.Profiles[idx];
            stateEffIds[idx] = new List<int>[5];
            for (int s = 0; s < 5; s++) stateEffIds[idx][s] = new List<int>();

            // s = 0: SummonCall
            var callSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddCallLayer(string? ani, int drawOver)
            {
                if (string.IsNullOrWhiteSpace(ani)) return;
                string norm = PvfArchive.NormalizePath(ani);
                if (!srcArchive.Contains(norm))
                    throw new FileNotFoundException($"PVF 缺少召唤动画: {norm}");
                string key = norm + "|" + drawOver;
                if (!callSeen.Add(key)) return;
                int id = AllocAeId();
                AppendAdditionalEffectType2Layer(aeTokens, id, norm, -70, 0, drawOver, pool);
                stateEffIds[idx][0].Add(id);
            }
            AddCallLayer(cat.CompanionAnis[0], 0);
            AddCallLayer(cat.CompanionAnis[4], cat.SummonPass[0]);
            AddCallLayer(cat.SummonExtraAnis[0], cat.SummonPass[1]);
            AddCallLayer(cat.SummonExtraAnis[1], cat.SummonPass[2]);

            // s = 1: SummonStay (type 2, direct monster/goblin/cxx_* paths, NO [draw over])
            string stayAni = !string.IsNullOrWhiteSpace(cat.CompanionAnis[1])
                ? PvfArchive.NormalizePath(cat.CompanionAnis[1]!)
                : throw new InvalidDataException($"Profile #{idx} 缺少 Stay 动画");
            string moveAni = !string.IsNullOrWhiteSpace(cat.CompanionAnis[2])
                ? PvfArchive.NormalizePath(cat.CompanionAnis[2]!)
                : stayAni;
            if (!srcArchive.Contains(stayAni) || !srcArchive.Contains(moveAni))
                throw new FileNotFoundException($"PVF 缺少待机/移动伴随动画: {stayAni} / {moveAni}");
            int stayId = AllocAeId();
            AppendAdditionalEffectType2(aeTokens, stayId, stayAni, moveAni, pool);
            stateEffIds[idx][1].Add(stayId);

            // s = 2: SummonCancel (使用 [type] 2 使角色移动时不断开召唤取消动画；P1 跳过 CompanionAnis[3] LOOP 白色躯干，保留 CompanionAnis[5..7])
            var cancelSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddCancelLayer(string? ani, int drawOver)
            {
                if (string.IsNullOrWhiteSpace(ani)) return;
                string norm = PvfArchive.NormalizePath(ani);
                if (!srcArchive.Contains(norm))
                    throw new FileNotFoundException($"PVF 缺少解除召唤动画: {norm}");
                string key = norm + "|" + drawOver;
                if (!cancelSeen.Add(key)) return;
                int id = AllocAeId();
                AppendAdditionalEffectType2Layer(aeTokens, id, norm, -70, 0, drawOver, pool);
                stateEffIds[idx][2].Add(id);
            }
            if (cat.Period >= 2)
                AddCancelLayer(cat.CompanionAnis[3], 0);
            AddCancelLayer(cat.CompanionAnis[5], cat.DeletePass[0]);
            AddCancelLayer(cat.CompanionAnis[6], cat.DeletePass[1]);
            AddCancelLayer(cat.CompanionAnis[7], cat.DeletePass[2]);

            // s = 3: TransformApply (fix pos 0,0, draw over 1)
            string tApply = PvfArchive.NormalizePath(cat.TransitionApplyAni);
            if (!srcArchive.Contains(tApply))
                throw new FileNotFoundException($"PVF 缺少变身启动过渡动画: {tApply}");
            int tApplyId = AllocAeId();
            AppendAdditionalEffectType1(aeTokens, tApplyId, tApply, 0, 0, 1, pool);
            stateEffIds[idx][3].Add(tApplyId);

            // s = 4: TransformCancel (fix pos 0,0, draw over 1)
            string tCancel = PvfArchive.NormalizePath(cat.TransitionCancelAni);
            if (!srcArchive.Contains(tCancel))
                throw new FileNotFoundException($"PVF 缺少解除变身过渡动画: {tCancel}");
            int tCancelId = AllocAeId();
            AppendAdditionalEffectType1(aeTokens, tCancelId, tCancel, 0, 0, 1, pool);
            stateEffIds[idx][4].Add(tCancelId);
        }
        putFile("etc/additionaleffectlist.etc", FusionBuilder.SerializeTokensPublic(aeTokens), 1);

        // E. 生成 280 套 [piece set ability] 1 套装脚本并注册 51000..51279 到 etc/equipmenteffectset.etc
        eesRaw = getPendingBytes("etc/equipmenteffectset.etc") ?? srcArchive.ReadRaw("etc/equipmenteffectset.etc");
        eesTokens = StripEquipmentEffectSetRange(srcArchive, ReadTokensFromRaw(eesRaw), pool,
            id => id >= StateEffectSetBase && id < StateEffectSetBase + Profiles.Length * 5);

        int addedPartSets = 0;
        for (int idx = 0; idx < Profiles.Length; idx++)
        {
            for (int s = 0; s < 5; s++)
            {
                int setId = StateEffectSetBase + idx * 5 + s;
                var effList = new List<int>(stateEffIds[idx][s]);
                if (s is 0 or 1 or 2)
                {
                    foreach (int fpId in footprintsByProfile[idx])
                        if (!effList.Contains(fpId)) effList.Add(fpId);
                }
                string relEqu = $"character/partset/95jp_dragon_state/dr_{idx}_{StateNames[s]}.equ";
                putFile("equipment/" + relEqu, BuildSinglePiecePartSetEqu(effList, pool), 1);
                AppendEquipmentEffectSetBlock(eesTokens, setId, relEqu, pool);
                addedPartSets++;
            }
        }
        putFile("etc/equipmenteffectset.etc", FusionBuilder.SerializeTokensPublic(eesTokens), 1);

        // F. 生成 560 件投影克隆上衣（280 常规 + 280 战斗），同步写入 effect 与 ref
        int addedCoatClones = 0;
        for (int idx = 0; idx < Profiles.Length; idx++)
        {
            var prof = Profiles[idx];
            if (!equLst.TryGetValue(prof.NormalIds[3], out string? normRel))
                throw new InvalidDataException($"equipment.lst 缺少常规上衣 {prof.NormalIds[3]}");
            if (!equLst.TryGetValue(prof.BattleIds[3], out string? batRel))
                throw new InvalidDataException($"equipment.lst 缺少战斗上衣 {prof.BattleIds[3]}");

            string normFull = PvfArchive.NormalizePath("equipment/" + normRel);
            string batFull = PvfArchive.NormalizePath("equipment/" + batRel);
            byte[] normBytes = getPendingBytes(normFull) ?? srcArchive.ReadRaw(normFull);
            byte[] batBytes = getPendingBytes(batFull) ?? srcArchive.ReadRaw(batFull);

            for (int s = 0; s < 5; s++)
            {
                int setId = StateEffectSetBase + idx * 5 + s;

                var nToks = ReadTokensFromRaw(normBytes);
                PatchAvatarTags(nToks, srcArchive, pool, null, null, null, setId, setId);
                string nRel = $"95jp_dragon_coat/n_{idx}_{s}.equ";
                putFile("equipment/" + nRel, FusionBuilder.SerializeTokensPublic(nToks), 1);
                addedEquipments.Add((NormalCoatProjectionBase + idx * 5 + s, nRel));

                var bToks = ReadTokensFromRaw(batBytes);
                PatchAvatarTags(bToks, srcArchive, pool, null, null, null, setId, setId);
                string bRel = $"95jp_dragon_coat/b_{idx}_{s}.equ";
                putFile("equipment/" + bRel, FusionBuilder.SerializeTokensPublic(bToks), 1);
                addedEquipments.Add((BattleCoatProjectionBase + idx * 5 + s, bRel));

                addedCoatClones += 2;
            }
        }

        // G. 修复 1~4 期龙袍/神兽 .ani 中导致纯白剪影的 MONOCHROME 255 255 255 为 LINEARDODGE
        int fixedWhiteMono = FixWhiteMonochromeAnis(srcArchive, pool, putFile, getPendingBytes);

        // H. 升级全 56 套副本技能触发特效 unique_buff_*.apd 为完整 1~4 期多层副本特效
        int upgradedBattleApds = UpgradeAllUniqueBuffApds(srcArchive, pool, putFile, getPendingBytes);

        return new DragonHudSummary(true, true, strippedType3, addedEffects, addedPartSets, addedCoatClones, fixedWhiteMono, upgradedBattleApds);
    }

    private static void MirrorAni(
        PvfArchive p90,
        string srcPath,
        string dstPath,
        ProtectedPvfWriter.StringPoolBuilder pool,
        Action<string, byte[], int> putFile)
    {
        string normSrc = PvfArchive.NormalizePath(srcPath);
        var entry = p90.Files.First(f => f.Path.Equals(normSrc, StringComparison.OrdinalIgnoreCase));
        byte[] data = entry.DataType == 1 ? FusionAudit.RemapTokens(p90, normSrc, pool) : p90.ReadRaw(normSrc);
        putFile(dstPath, data, entry.DataType);
    }

    private static List<(byte Type, int Value)> ReadTokensFromRaw(byte[] raw)
    {
        if (raw.Length % 5 != 0)
            throw new InvalidDataException($"Token 字节流长度不是 5 的倍数: {raw.Length}");
        var list = new List<(byte, int)>(raw.Length / 5);
        for (int pos = 0; pos + 5 <= raw.Length; pos += 5)
        {
            byte t = raw[pos];
            int v = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos + 1, 4));
            list.Add((t, v));
        }
        return list;
    }

    private static void AppendAdditionalEffectType1(
        List<(byte Type, int Value)> tokens,
        int index,
        string aniPath,
        int fixX,
        int fixY,
        int drawOver,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        tokens.Add((3, pool.GetOrAddScriptString("[effect]")));
        tokens.Add((3, pool.GetOrAddScriptString("[index]")));
        tokens.Add((0, index));
        tokens.Add((3, pool.GetOrAddScriptString("[type]")));
        tokens.Add((0, 1));
        tokens.Add((3, pool.GetOrAddScriptString("[animation]")));
        tokens.Add((6, pool.GetOrAddScriptString(aniPath)));
        tokens.Add((3, pool.GetOrAddScriptString("[/animation]")));
        tokens.Add((3, pool.GetOrAddScriptString("[fix position x]")));
        tokens.Add((0, fixX));
        tokens.Add((3, pool.GetOrAddScriptString("[fix position y]")));
        tokens.Add((0, fixY));
        tokens.Add((3, pool.GetOrAddScriptString("[draw over]")));
        tokens.Add((0, drawOver));
        tokens.Add((3, pool.GetOrAddScriptString("[/effect]")));
    }

    private static void AppendAdditionalEffectType2(
        List<(byte Type, int Value)> tokens,
        int index,
        string stayAni,
        string moveAni,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        tokens.Add((3, pool.GetOrAddScriptString("[effect]")));
        tokens.Add((3, pool.GetOrAddScriptString("[index]")));
        tokens.Add((0, index));
        tokens.Add((3, pool.GetOrAddScriptString("[type]")));
        tokens.Add((0, 2));
        tokens.Add((3, pool.GetOrAddScriptString("[animation]")));
        tokens.Add((6, pool.GetOrAddScriptString(stayAni)));
        tokens.Add((6, pool.GetOrAddScriptString(EmptyAniPath)));
        tokens.Add((6, pool.GetOrAddScriptString(moveAni)));
        tokens.Add((6, pool.GetOrAddScriptString(EmptyAniPath)));
        tokens.Add((3, pool.GetOrAddScriptString("[/animation]")));
        tokens.Add((3, pool.GetOrAddScriptString("[fix position x]")));
        tokens.Add((0, -70));
        tokens.Add((3, pool.GetOrAddScriptString("[fix position y]")));
        tokens.Add((0, 0));
        tokens.Add((3, pool.GetOrAddScriptString("[/effect]")));
    }

    private static void AppendAdditionalEffectType2Layer(
        List<(byte Type, int Value)> tokens,
        int index,
        string aniPath,
        int fixX,
        int fixY,
        int drawOver,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        string leftAni = drawOver == 0 ? aniPath : EmptyAniPath;
        string rightAni = drawOver != 0 ? aniPath : EmptyAniPath;
        tokens.Add((3, pool.GetOrAddScriptString("[effect]")));
        tokens.Add((3, pool.GetOrAddScriptString("[index]")));
        tokens.Add((0, index));
        tokens.Add((3, pool.GetOrAddScriptString("[type]")));
        tokens.Add((0, 2));
        tokens.Add((3, pool.GetOrAddScriptString("[animation]")));
        tokens.Add((6, pool.GetOrAddScriptString(leftAni)));
        tokens.Add((6, pool.GetOrAddScriptString(rightAni)));
        tokens.Add((6, pool.GetOrAddScriptString(leftAni)));
        tokens.Add((6, pool.GetOrAddScriptString(rightAni)));
        tokens.Add((3, pool.GetOrAddScriptString("[/animation]")));
        tokens.Add((3, pool.GetOrAddScriptString("[fix position x]")));
        tokens.Add((0, fixX));
        tokens.Add((3, pool.GetOrAddScriptString("[fix position y]")));
        tokens.Add((0, fixY));
        tokens.Add((3, pool.GetOrAddScriptString("[draw over]")));
        tokens.Add((0, drawOver));
        tokens.Add((3, pool.GetOrAddScriptString("[/effect]")));
    }

    private static void AppendAdditionalEffectType3(
        List<(byte Type, int Value)> tokens,
        int index,
        string footAni,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        tokens.Add((3, pool.GetOrAddScriptString("[effect]")));
        tokens.Add((3, pool.GetOrAddScriptString("[index]")));
        tokens.Add((0, index));
        tokens.Add((3, pool.GetOrAddScriptString("[type]")));
        tokens.Add((0, 3));
        tokens.Add((3, pool.GetOrAddScriptString("[animation]")));
        tokens.Add((6, pool.GetOrAddScriptString(footAni)));
        tokens.Add((3, pool.GetOrAddScriptString("[/animation]")));
        tokens.Add((3, pool.GetOrAddScriptString("[fix position x]")));
        tokens.Add((0, -10));
        tokens.Add((3, pool.GetOrAddScriptString("[default term]")));
        tokens.Add((0, 250));
        tokens.Add((3, pool.GetOrAddScriptString("[dash term]")));
        tokens.Add((0, 150));
        tokens.Add((3, pool.GetOrAddScriptString("[/effect]")));
    }

    private static byte[] BuildUniqueBuffApd(
        IReadOnlyList<(string AniPath, int DrawOver)> layers,
        int duration,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var t = new List<(byte Type, int Value)>
        {
            (3, pool.GetOrAddScriptString("[type]")),
            (6, pool.GetOrAddScriptString("animation to character")),
            (3, pool.GetOrAddScriptString("[duration]")),
            (0, duration),
            (3, pool.GetOrAddScriptString("[buff]")),
            (0, 0),
            (3, pool.GetOrAddScriptString("[show buff icon]")),
            (0, 0),
            (3, pool.GetOrAddScriptString("[string data]")),
        };
        foreach (var (aniPath, _) in layers)
        {
            string normalized = PvfArchive.NormalizePath(aniPath);
            string prefixed = normalized.StartsWith("../../", StringComparison.Ordinal) ? normalized : "../../" + normalized;
            t.Add((6, pool.GetOrAddScriptString(prefixed)));
        }
        t.Add((3, pool.GetOrAddScriptString("[/string data]")));
        t.Add((3, pool.GetOrAddScriptString("[int data]")));
        foreach (var (_, drawOver) in layers)
        {
            t.Add((0, drawOver != 0 ? 100 : -100));
            t.Add((0, 0));
            t.Add((0, 0));
        }
        t.Add((3, pool.GetOrAddScriptString("[/int data]")));
        t.Add((3, pool.GetOrAddScriptString("[float data]")));
        for (int i = 0; i < layers.Count; i++)
            t.Add((0, 0));
        t.Add((3, pool.GetOrAddScriptString("[/float data]")));
        t.Add((3, pool.GetOrAddScriptString("[max overlap]")));
        t.Add((0, 1));
        t.Add((3, pool.GetOrAddScriptString("[create limit count]")));
        t.Add((0, 1));
        t.Add((3, pool.GetOrAddScriptString("[renewal appendage]")));
        t.Add((0, 1));
        return FusionBuilder.SerializeTokensPublic(t);
    }

    private static int FixWhiteMonochromeAnis(
        PvfArchive srcArchive,
        ProtectedPvfWriter.StringPoolBuilder pool,
        Action<string, byte[], int> putFile,
        Func<string, byte[]?> getPendingBytes)
    {
        int linearDodgeStr = pool.GetOrAddScriptString("LINEARDODGE");
        int updatedFiles = 0;
        foreach (var f in srcArchive.Files)
        {
            if (!f.Path.EndsWith(".ani", StringComparison.OrdinalIgnoreCase)) continue;
            if (!f.Path.StartsWith("monster/goblin/cxx_", StringComparison.OrdinalIgnoreCase) &&
                !f.Path.StartsWith("uniquebeast/", StringComparison.OrdinalIgnoreCase))
                continue;

            byte[] raw = getPendingBytes(f.Path) ?? srcArchive.ReadRaw(f.Path);
            var toks = ReadTokensFromRaw(raw);
            bool modified = false;
            var outToks = new List<(byte Type, int Value)>(toks.Count);
            for (int i = 0; i < toks.Count; i++)
            {
                if (i + 4 < toks.Count &&
                    toks[i].Type == 3 &&
                    string.Equals(ResolveFromPoolOrArchive(toks[i].Value, srcArchive, pool), "[GRAPHIC EFFECT]", StringComparison.OrdinalIgnoreCase) &&
                    toks[i + 1].Type == 6 &&
                    string.Equals(ResolveFromPoolOrArchive(toks[i + 1].Value, srcArchive, pool), "MONOCHROME", StringComparison.OrdinalIgnoreCase) &&
                    toks[i + 2].Type == 0 && toks[i + 2].Value == 255 &&
                    toks[i + 3].Type == 0 && toks[i + 3].Value == 255 &&
                    toks[i + 4].Type == 0 && toks[i + 4].Value == 255)
                {
                    outToks.Add(toks[i]);
                    outToks.Add((6, linearDodgeStr));
                    i += 4;
                    modified = true;
                }
                else
                {
                    outToks.Add(toks[i]);
                }
            }
            if (modified)
            {
                putFile(f.Path, FusionBuilder.SerializeTokensPublic(outToks), f.DataType);
                updatedFiles++;
            }
        }
        return updatedFiles;
    }

    private static int UpgradeAllUniqueBuffApds(
        PvfArchive srcArchive,
        ProtectedPvfWriter.StringPoolBuilder pool,
        Action<string, byte[], int> putFile,
        Func<string, byte[]?> getPendingBytes)
    {
        var byKey = new Dictionary<string, List<DragonBattleEffectRange>>(StringComparer.OrdinalIgnoreCase);
        foreach (var eff in DragonRobeBattleBuffData.Effects)
        {
            if (!byKey.TryGetValue(eff.Key, out var list))
            {
                list = [];
                byKey[eff.Key] = list;
            }
            list.Add(eff);
        }

        string[] periodSuffix = ["", "1st", "2nd", "3rd", "4th"];
        int updated = 0;
        var seenApdIds = new HashSet<int>();

        foreach (var prof in Profiles)
        {
            string equPath = PvfArchive.NormalizePath($"equipment/character/partset/95jp_visual/unique_buff_{prof.UniqueBuffSetId}.equ");
            byte[]? equRaw = getPendingBytes(equPath) ?? (srcArchive.Contains(equPath) ? srcArchive.ReadRaw(equPath) : null);
            if (equRaw is null) continue;

            var equToks = ReadTokensFromRaw(equRaw);
            int apdId = -1;
            int equDur = 1900;
            for (int i = 0; i + 1 < equToks.Count; i++)
            {
                if (equToks[i].Type != 3 || equToks[i + 1].Type != 0) continue;
                string tag = ResolveFromPoolOrArchive(equToks[i].Value, srcArchive, pool);
                if (tag.Equals("[appendage]", StringComparison.OrdinalIgnoreCase) && apdId < 0)
                    apdId = equToks[i + 1].Value;
                else if (tag.Equals("[equipment duration]", StringComparison.OrdinalIgnoreCase))
                    equDur = equToks[i + 1].Value;
            }
            if (apdId < 0 || !seenApdIds.Add(apdId)) continue;

            string baseSlug = prof.Slug
                .Replace("_period2", "", StringComparison.Ordinal)
                .Replace("_period3", "", StringComparison.Ordinal)
                .Replace("_period4", "", StringComparison.Ordinal);
            string key = baseSlug + periodSuffix[prof.Period];
            if (!byKey.TryGetValue(key, out var ranges))
                throw new InvalidDataException($"缺少副本特效映射键: {key}");

            var layers = new List<(string AniPath, int DrawOver)>();
            foreach (var r in ranges)
            {
                for (int layerIdx = r.First; layerIdx <= r.Last; layerIdx++)
                {
                    string aniPath = PvfArchive.NormalizePath(r.FormatPath.Replace("%02d", layerIdx.ToString("D2")));
                    if (!srcArchive.Contains(aniPath) && getPendingBytes(aniPath) is null)
                        throw new FileNotFoundException($"PVF 缺少副本特效动画: {aniPath}");
                    layers.Add((aniPath, r.DrawOver));
                }
            }

            string apdPath = PvfArchive.NormalizePath($"appendage/95jp_avatar_visual/unique_buff_{apdId}.apd");
            putFile(apdPath, BuildUniqueBuffApd(layers, equDur, pool), 1);
            updated++;
        }
        return updated;
    }

    private sealed record StarterAndCapsuleStats(bool PatchedQuest, bool ImportedBox, bool PatchedCapsule);

    private static StarterAndCapsuleStats PatchStarterQuestAndCapsules(
        PvfArchive srcArchive,
        PvfArchive? p90,
        ProtectedPvfWriter.StringPoolBuilder pool,
        Action<string, byte[], int> putFile,
        Func<string, byte[]?> getPendingBytes)
    {
        bool patchedQuest = false;
        const string qstPath = "n_quest/quest_renewal/epic_quest/elvengard/elvengard_epic_01.qst";
        if (srcArchive.Contains(qstPath))
        {
            byte[] raw = getPendingBytes(qstPath) ?? srcArchive.ReadRaw(qstPath);
            var toks = ReadTokensFromRaw(raw);
            int startIdx = -1, endIdx = -1;
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i].Type != 3) continue;
                string tag = ResolveFromPoolOrArchive(toks[i].Value, srcArchive, pool);
                if (startIdx < 0 && tag.Equals("[reward int data]", StringComparison.OrdinalIgnoreCase))
                    startIdx = i;
                else if (startIdx >= 0 && tag.Equals("[/reward int data]", StringComparison.OrdinalIgnoreCase))
                {
                    endIdx = i;
                    break;
                }
            }
            if (startIdx >= 0 && endIdx > startIdx)
            {
                var updatedToks = new List<(byte Type, int Value)>(startIdx + 6 + (toks.Count - endIdx));
                for (int i = 0; i <= startIdx; i++) updatedToks.Add(toks[i]);
                updatedToks.Add((0, 10165055));
                updatedToks.Add((0, 1));
                updatedToks.Add((0, 10089766));
                updatedToks.Add((0, 1));
                for (int i = endIdx; i < toks.Count; i++) updatedToks.Add(toks[i]);
                putFile(qstPath, FusionBuilder.SerializeTokensPublic(updatedToks), 1);
                patchedQuest = true;
            }
        }

        bool importedBox = false;
        if (p90 is not null)
        {
            string? srcBoxPath = p90.Contains("stackable/10089766.stk")
                ? "stackable/10089766.stk"
                : (p90.Contains("stackable/10089001/10089766.stk") ? "stackable/10089001/10089766.stk" : null);
            if (srcBoxPath is not null)
            {
                byte[] remapped = FusionAudit.RemapTokens(p90, srcBoxPath, pool);
                putFile("stackable/10089001/10089766.stk", remapped, 1);
                importedBox = true;
            }
        }

        bool patchedCapsule = false;
        const string capPath = "stackable/10303001/10303200.stk";
        if (srcArchive.Contains(capPath))
        {
            byte[] raw = getPendingBytes(capPath) ?? srcArchive.ReadRaw(capPath);
            var toks = ReadTokensFromRaw(raw);
            var outToks = new List<(byte Type, int Value)>(toks.Count);
            for (int i = 0; i < toks.Count; i++)
            {
                if (toks[i].Type == 3)
                {
                    string tag = ResolveFromPoolOrArchive(toks[i].Value, srcArchive, pool);
                    if (tag.Equals("[maximum level]", StringComparison.OrdinalIgnoreCase) && i + 1 < toks.Count && toks[i + 1].Type == 0)
                    {
                        outToks.Add(toks[i]);
                        outToks.Add((0, 94));
                        i += 1;
                        patchedCapsule = true;
                        continue;
                    }
                    if (tag.Equals("[explain]", StringComparison.OrdinalIgnoreCase) && i + 1 < toks.Count && toks[i + 1].Type is 6 or 8)
                    {
                        string exp = ResolveFromPoolOrArchive(toks[i + 1].Value, srcArchive, pool);
                        if (!exp.Contains("Lv.95", StringComparison.Ordinal))
                            exp = exp.TrimEnd() + "\n\n    使用后可从Lv.1直接成长至Lv.95。";
                        outToks.Add(toks[i]);
                        outToks.Add((6, pool.GetOrAddScriptString(exp)));
                        i += 1;
                        continue;
                    }
                    if (tag.Equals("[increase status type]", StringComparison.OrdinalIgnoreCase) &&
                        i + 1 < toks.Count && toks[i + 1].Type is 6 or 8 &&
                        ResolveFromPoolOrArchive(toks[i + 1].Value, srcArchive, pool).Equals("[levelUpByTable]", StringComparison.OrdinalIgnoreCase))
                    {
                        int closeIdx = -1;
                        for (int j = i + 2; j < toks.Count; j++)
                        {
                            if (toks[j].Type == 3 &&
                                ResolveFromPoolOrArchive(toks[j].Value, srcArchive, pool).Equals("[/increase status type]", StringComparison.OrdinalIgnoreCase))
                            {
                                closeIdx = j;
                                break;
                            }
                        }
                        if (closeIdx > i + 1)
                        {
                            outToks.Add(toks[i]);
                            outToks.Add(toks[i + 1]);
                            outToks.Add((0, 1));
                            outToks.Add((0, 94));
                            outToks.Add((0, 95));
                            i = closeIdx - 1;
                            patchedCapsule = true;
                            continue;
                        }
                    }
                }
                outToks.Add(toks[i]);
            }
            if (patchedCapsule)
                putFile(capPath, FusionBuilder.SerializeTokensPublic(outToks), 1);
        }

        return new StarterAndCapsuleStats(patchedQuest, importedBox, patchedCapsule);
    }

    private static byte[] BuildGunBladerUniqueBuffEqu(int[] skills, int apdId, int duration, ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var t = new List<(byte Type, int Value)>
        {
            (3, pool.GetOrAddScriptString("[piece set ability]")),
            (0, 8)
        };
        foreach (int skillId in skills)
        {
            t.Add((3, pool.GetOrAddScriptString("[if]")));
            t.Add((3, pool.GetOrAddScriptString("[module]")));
            t.Add((6, pool.GetOrAddScriptString("[dungeon]")));
            t.Add((3, pool.GetOrAddScriptString("[/module]")));
            t.Add((3, pool.GetOrAddScriptString("[event use skill]")));
            t.Add((6, pool.GetOrAddScriptString("gun blader")));
            t.Add((0, skillId));
            t.Add((3, pool.GetOrAddScriptString("[/if]")));
            t.Add((3, pool.GetOrAddScriptString("[then]")));
            t.Add((3, pool.GetOrAddScriptString("[target]")));
            t.Add((6, pool.GetOrAddScriptString("myself")));
            t.Add((0, -1));
            t.Add((3, pool.GetOrAddScriptString("[equipment duration]")));
            t.Add((0, duration));
            t.Add((3, pool.GetOrAddScriptString("[probability]")));
            t.Add((0, 100));
            t.Add((3, pool.GetOrAddScriptString("[appendage]")));
            t.Add((0, apdId));
            t.Add((3, pool.GetOrAddScriptString("[/then]")));
        }
        t.Add((3, pool.GetOrAddScriptString("[/piece set ability]")));
        return FusionBuilder.SerializeTokensPublic(t);
    }

    private static byte[] BuildType3PartSetEqu(int[] additionalEffectIds, ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var t = new List<(byte Type, int Value)>
        {
            (3, pool.GetOrAddScriptString("[piece set ability]")),
            (0, 8)
        };
        foreach (int effId in additionalEffectIds)
        {
            t.Add((3, pool.GetOrAddScriptString("[additional effect index]")));
            t.Add((0, effId));
        }
        t.Add((3, pool.GetOrAddScriptString("[/piece set ability]")));
        return FusionBuilder.SerializeTokensPublic(t);
    }

    private static void AppendEquipmentEffectSetBlock(
        List<(byte Type, int Value)> tokens,
        int id,
        string relPath,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        tokens.Add((3, pool.GetOrAddScriptString("[effect equipment part set]")));
        tokens.Add((0, id));
        tokens.Add((6, pool.GetOrAddScriptString(relPath)));
        foreach (string partTag in AvatarPartTags)
            tokens.Add((6, pool.GetOrAddScriptString(partTag)));
        tokens.Add((3, pool.GetOrAddScriptString("[/effect equipment part set]")));
    }

    private static void PatchAvatarTags(
        List<(byte Type, int Value)> toks,
        PvfArchive p95,
        ProtectedPvfWriter.StringPoolBuilder pool,
        int? grade,
        int? rarity,
        int? partSetIndex,
        int effPartSet,
        int refEffPartSet)
    {
        void SetSingleIntTag(string tagName, int val)
        {
            int tagId = pool.GetOrAddScriptString(tagName);
            for (int i = 0; i + 1 < toks.Count; i++)
            {
                if (toks[i].Type == 3 && toks[i].Value == tagId && toks[i + 1].Type == 0)
                {
                    toks[i + 1] = (0, val);
                    return;
                }
            }
            toks.Add((3, tagId));
            toks.Add((0, val));
        }

        if (grade.HasValue) SetSingleIntTag("[grade]", grade.Value);
        if (rarity.HasValue) SetSingleIntTag("[rarity]", rarity.Value);
        if (partSetIndex.HasValue) SetSingleIntTag("[part set index]", partSetIndex.Value);
        SetSingleIntTag("[effect part set index]", effPartSet);
        SetSingleIntTag("[reference effect part set index]", refEffPartSet);
    }

    private static void PatchBattleCloneTags(
        List<(byte Type, int Value)> toks,
        PvfArchive p95,
        ProtectedPvfWriter.StringPoolBuilder pool,
        int battleVariation)
    {
        int nameTag = pool.GetOrAddScriptString("[name]");
        int varTag = pool.GetOrAddScriptString("[variation]");
        for (int i = 0; i + 1 < toks.Count; i++)
        {
            if (toks[i].Type == 3 && toks[i].Value == nameTag && toks[i + 1].Type is 6 or 8)
            {
                string orig = ResolveFromPoolOrArchive(toks[i + 1].Value, p95, pool);
                if (!orig.EndsWith("(战斗)", StringComparison.Ordinal))
                    toks[i + 1] = (toks[i + 1].Type, pool.GetOrAddScriptString(orig + "(战斗)"));
            }
            else if (toks[i].Type == 3 && toks[i].Value == varTag && i + 2 < toks.Count &&
                     toks[i + 1].Type == 0 && toks[i + 2].Type == 0)
            {
                toks[i + 1] = (0, battleVariation);
                toks[i + 2] = (0, 0);
            }
        }
    }

    private static byte[] PatchFruitEventButton(
        PvfArchive srcArchive,
        List<(byte Type, int Value)> tokens,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type != 3 ||
                !string.Equals(ResolveFromPoolOrArchive(tokens[i].Value, srcArchive, pool), "[info]", StringComparison.OrdinalIgnoreCase))
                continue;

            int blockEnd = i + 1;
            int idVal = -1;
            int imgStartTagIdx = -1;
            int countryTagIdx = -1;
            int tooltipTagIdx = -1;

            while (blockEnd < tokens.Count)
            {
                if (tokens[blockEnd].Type == 3)
                {
                    string tag = ResolveFromPoolOrArchive(tokens[blockEnd].Value, srcArchive, pool);
                    if (string.Equals(tag, "[/info]", StringComparison.OrdinalIgnoreCase))
                        break;
                    if (string.Equals(tag, "[id]", StringComparison.OrdinalIgnoreCase) &&
                        blockEnd + 1 < tokens.Count && tokens[blockEnd + 1].Type == 0)
                        idVal = tokens[blockEnd + 1].Value;
                    else if (string.Equals(tag, "[img countryCode]", StringComparison.OrdinalIgnoreCase))
                        countryTagIdx = blockEnd;
                    else if (string.Equals(tag, "[imageStartIndex]", StringComparison.OrdinalIgnoreCase))
                        imgStartTagIdx = blockEnd;
                    else if (string.Equals(tag, "[tooltip]", StringComparison.OrdinalIgnoreCase))
                        tooltipTagIdx = blockEnd;
                }
                blockEnd++;
            }

            if (idVal == 1186)
            {
                if (imgStartTagIdx < 0 || imgStartTagIdx + 1 >= blockEnd || tokens[imgStartTagIdx + 1].Type != 0)
                    throw new InvalidDataException("informationbuttoninfo.evn [id] 1186 缺少 [imageStartIndex]");
                tokens[imgStartTagIdx + 1] = (0, 637);

                if (tooltipTagIdx >= 0 && tooltipTagIdx + 2 < blockEnd &&
                    tokens[tooltipTagIdx + 1].Type is 6 or 8 && tokens[tooltipTagIdx + 2].Type is 6 or 8)
                {
                    tokens[tooltipTagIdx + 1] = (6, pool.GetOrAddScriptString("enable"));
                    tokens[tooltipTagIdx + 2] = (6, pool.GetOrAddScriptString("幸运水果机"));
                }
                else
                {
                    tokens.Insert(imgStartTagIdx + 2, (6, pool.GetOrAddScriptString("幸运水果机")));
                    tokens.Insert(imgStartTagIdx + 2, (6, pool.GetOrAddScriptString("enable")));
                    tokens.Insert(imgStartTagIdx + 2, (3, pool.GetOrAddScriptString("[tooltip]")));
                }

                if (countryTagIdx >= 0 && countryTagIdx + 1 < blockEnd && tokens[countryTagIdx + 1].Type is 6 or 8)
                {
                    tokens[countryTagIdx + 1] = (6, pool.GetOrAddScriptString("chn"));
                }
                else
                {
                    tokens.Insert(imgStartTagIdx, (6, pool.GetOrAddScriptString("chn")));
                    tokens.Insert(imgStartTagIdx, (3, pool.GetOrAddScriptString("[img countryCode]")));
                }

                return FusionBuilder.SerializeTokensPublic(tokens);
            }

            i = blockEnd;
        }

        throw new InvalidDataException("informationbuttoninfo.evn 未找到 [id] 1186 区块");
    }

    private static byte[] BuildEmptyTransparentAni(ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var t = new List<(byte Type, int Value)>
        {
            (3, pool.GetOrAddScriptString("[LOOP]")),
            (0, 0),
            (3, pool.GetOrAddScriptString("[SHADOW]")),
            (0, 0),
            (3, pool.GetOrAddScriptString("[FRAME MAX]")),
            (0, 1),
            (3, pool.GetOrAddScriptString("[FRAME000]")),
            (3, pool.GetOrAddScriptString("[IMAGE]")),
            (6, pool.GetOrAddScriptString("")),
            (0, 0),
            (3, pool.GetOrAddScriptString("[IMAGE POS]")),
            (0, 0),
            (0, 0),
            (3, pool.GetOrAddScriptString("[DELAY]")),
            (0, 10),
        };
        return FusionBuilder.SerializeTokensPublic(t);
    }

    private static (byte[] Bytes, List<int> KeptIds, bool RemovedAny) StripLegacyCompanionFromPartSet(
        PvfArchive srcArchive,
        byte[] raw,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var toks = ReadTokensFromRaw(raw);
        var outToks = new List<(byte Type, int Value)>(toks.Count);
        var kept = new List<int>();
        bool removedAny = false;

        for (int i = 0; i < toks.Count; i++)
        {
            if (toks[i].Type == 3 && i + 1 < toks.Count && toks[i + 1].Type == 0 &&
                string.Equals(ResolveFromPoolOrArchive(toks[i].Value, srcArchive, pool), "[additional effect index]", StringComparison.OrdinalIgnoreCase))
            {
                int effId = toks[i + 1].Value;
                if (effId >= 601000 && effId <= 601055)
                {
                    removedAny = true;
                    i++;
                    continue;
                }
                kept.Add(effId);
            }
            outToks.Add(toks[i]);
        }

        return (FusionBuilder.SerializeTokensPublic(outToks), kept, removedAny);
    }

    private static List<(byte Type, int Value)> StripAdditionalEffectsRange(
        PvfArchive srcArchive,
        List<(byte Type, int Value)> tokens,
        ProtectedPvfWriter.StringPoolBuilder pool,
        Func<int, bool> shouldDrop,
        out HashSet<int> keptIds)
    {
        var result = new List<(byte Type, int Value)>(tokens.Count);
        keptIds = new HashSet<int>();

        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type == 3 &&
                string.Equals(ResolveFromPoolOrArchive(tokens[i].Value, srcArchive, pool), "[effect]", StringComparison.OrdinalIgnoreCase))
            {
                int end = i + 1;
                int id = -1;
                while (end < tokens.Count)
                {
                    if (tokens[end].Type == 3)
                    {
                        string t = ResolveFromPoolOrArchive(tokens[end].Value, srcArchive, pool);
                        if (string.Equals(t, "[/effect]", StringComparison.OrdinalIgnoreCase))
                            break;
                        if (string.Equals(t, "[index]", StringComparison.OrdinalIgnoreCase) &&
                            end + 1 < tokens.Count && tokens[end + 1].Type == 0)
                            id = tokens[end + 1].Value;
                    }
                    end++;
                }

                int stopIdx = end < tokens.Count ? end : tokens.Count - 1;
                if (id >= 0 && shouldDrop(id))
                {
                    i = stopIdx;
                    continue;
                }
                if (id >= 0) keptIds.Add(id);
                for (int k = i; k <= stopIdx; k++)
                    result.Add(tokens[k]);
                i = stopIdx;
                continue;
            }
            result.Add(tokens[i]);
        }

        return result;
    }

    private static List<(byte Type, int Value)> StripEquipmentEffectSetRange(
        PvfArchive srcArchive,
        List<(byte Type, int Value)> tokens,
        ProtectedPvfWriter.StringPoolBuilder pool,
        Func<int, bool> shouldDrop)
    {
        var result = new List<(byte Type, int Value)>(tokens.Count);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Type == 3 &&
                string.Equals(ResolveFromPoolOrArchive(tokens[i].Value, srcArchive, pool), "[effect equipment part set]", StringComparison.OrdinalIgnoreCase))
            {
                int id = (i + 1 < tokens.Count && tokens[i + 1].Type == 0) ? tokens[i + 1].Value : -1;
                int end = i + 1;
                while (end < tokens.Count)
                {
                    if (tokens[end].Type == 3 &&
                        string.Equals(ResolveFromPoolOrArchive(tokens[end].Value, srcArchive, pool), "[/effect equipment part set]", StringComparison.OrdinalIgnoreCase))
                        break;
                    end++;
                }
                int stopIdx = end < tokens.Count ? end : tokens.Count - 1;
                if (id >= 0 && shouldDrop(id))
                {
                    i = stopIdx;
                    continue;
                }
                for (int k = i; k <= stopIdx; k++)
                    result.Add(tokens[k]);
                i = stopIdx;
                continue;
            }
            result.Add(tokens[i]);
        }
        return result;
    }

    private static byte[] BuildSinglePiecePartSetEqu(IReadOnlyList<int> additionalEffectIds, ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var t = new List<(byte Type, int Value)>
        {
            (3, pool.GetOrAddScriptString("[piece set ability]")),
            (0, 1)
        };
        foreach (int effId in additionalEffectIds)
        {
            t.Add((3, pool.GetOrAddScriptString("[additional effect index]")));
            t.Add((0, effId));
        }
        t.Add((3, pool.GetOrAddScriptString("[/piece set ability]")));
        return FusionBuilder.SerializeTokensPublic(t);
    }

    private static byte[] BuildEquipmentLstWithClones(
        PvfArchive srcArchive,
        IReadOnlyList<(int Id, string RelPath)> clones,
        ProtectedPvfWriter.StringPoolBuilder pool)
    {
        var toks = ReadTokensFromRaw(srcArchive.ReadRaw("equipment/equipment.lst"));
        var kept = new List<(byte Type, int Value)>(toks.Count + clones.Count * 2);
        byte strType = FusionAudit.DetectLstStringTokenType(srcArchive, "equipment/equipment.lst");

        for (int i = 0; i < toks.Count; i++)
        {
            if (i + 1 < toks.Count && toks[i].Type == 0 && toks[i + 1].Type is 3 or 6 or 7)
            {
                int id = toks[i].Value;
                if (id >= NormalCoatProjectionBase && id < BattleCoatProjectionBase + 1000)
                {
                    i++;
                    continue;
                }
                kept.Add(toks[i]);
                kept.Add(toks[i + 1]);
                i++;
                continue;
            }
            kept.Add(toks[i]);
        }

        var existingIds = new HashSet<int>();
        for (int i = 0; i + 1 < kept.Count; i++)
        {
            if (kept[i].Type == 0 && kept[i + 1].Type is 3 or 6 or 7)
            {
                existingIds.Add(kept[i].Value);
                i++;
            }
        }

        foreach (var (id, relPath) in clones)
        {
            if (!existingIds.Add(id)) continue;
            kept.Add((0, id));
            kept.Add((strType, pool.GetOrAddPath(relPath)));
        }

        return FusionBuilder.SerializeTokensPublic(kept);
    }

    private static string ResolveFromPoolOrArchive(int strId, PvfArchive p95, ProtectedPvfWriter.StringPoolBuilder pool)
    {
        return pool.TryResolveString(strId, out string? s) ? s! : p95.ResolveString(strId);
    }
}
