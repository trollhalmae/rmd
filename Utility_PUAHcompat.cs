using System;
using System.Reflection;
using Verse;

namespace CrossMapWorkMVP
{
    [StaticConstructorOnStartup]
    public static class PUAHCompat
    {
        private static bool _resolved;
        private static Type _tCompHauledToInv;
        private static FieldInfo _fiContainer;
        private static PropertyInfo _piContainer;

        static PUAHCompat()
        {
            Resolve();
        }

        public static bool IsActive
        {
            get { Resolve(); return _tCompHauledToInv != null && (_fiContainer != null || _piContainer != null); }
        }

        private static void Resolve()
        {
            if (_resolved) return;
            _resolved = true;

            try
            {
                // 1) PickUpAndHaul 어셈블리에서 CompHauledToInventory 타입 찾기
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string an = asm.GetName().Name ?? "";
                    if (an.IndexOf("PickUpAndHaul", StringComparison.OrdinalIgnoreCase) < 0)
                        continue;

                    // 네 디컴파일 목록에 있는 정확한 타입명
                    _tCompHauledToInv = asm.GetType("PickUpAndHaul.CompHauledToInventory", throwOnError: false)
                                     ?? asm.GetType("CompHauledToInventory", throwOnError: false);

                    if (_tCompHauledToInv == null)
                        continue;

                    // 2) Comp 안에 ThingOwner 컨테이너 필드/프로퍼티 찾기
                    // 보통 이름이 container / innerContainer / hauledThings / things 등으로 되어 있음
                    BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

                    _fiContainer = _tCompHauledToInv.GetField("container", flags)
                                 ?? _tCompHauledToInv.GetField("innerContainer", flags)
                                 ?? _tCompHauledToInv.GetField("things", flags)
                                 ?? _tCompHauledToInv.GetField("hauledThings", flags);

                    _piContainer = _tCompHauledToInv.GetProperty("Container", flags)
                                 ?? _tCompHauledToInv.GetProperty("container", flags)
                                 ?? _tCompHauledToInv.GetProperty("InnerContainer", flags)
                                 ?? _tCompHauledToInv.GetProperty("innerContainer", flags);

                    Log.Message($"[CrossMapWorkMVP] PUAHCompat resolved comp={_tCompHauledToInv.FullName} field={_fiContainer?.Name ?? "null"} prop={_piContainer?.Name ?? "null"}");
                    return;
                }

                Log.Warning("[CrossMapWorkMVP] PUAHCompat: PickUpAndHaul assembly/type not found.");
            }
            catch (Exception e)
            {
                Log.Warning($"[CrossMapWorkMVP] PUAHCompat resolve failed: {e}");
            }
        }

        // 핵심: PUAH 전용 컨테이너(ThingOwner)에 아이템을 밀어넣기
        public static bool TryTakeToInventory(Pawn pawn, Thing thing, int count)
        {
            if (pawn == null || thing == null || count <= 0) return false;
            Resolve();
            if (!IsActive) return false;

            try
            {
                // pawn.AllComps에서 CompHauledToInventory 찾기 (제네릭 GetComp 못 쓰는 상황이라 이게 제일 안전)
                var comps = pawn.AllComps;
                if (comps == null) return false;

                object comp = null;
                for (int i = 0; i < comps.Count; i++)
                {
                    var c = comps[i];
                    if (c == null) continue;
                    if (_tCompHauledToInv.IsInstanceOfType(c))
                    {
                        comp = c;
                        break;
                    }
                }
                if (comp == null) return false;

                object ownerObj = null;
                if (_fiContainer != null) ownerObj = _fiContainer.GetValue(comp);
                if (ownerObj == null && _piContainer != null) ownerObj = _piContainer.GetValue(comp, null);
                if (ownerObj == null) return false;

                // ThingOwner는 Verse.ThingOwner. TryAddOrTransfer 오버로드가 버전마다 int/bool이라 리플렉션으로 처리
                var ownerType = ownerObj.GetType();
                var mi = ownerType.GetMethod("TryAddOrTransfer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (mi == null) return false;

                // TryAddOrTransfer(Thing, int, bool) / (Thing, int) 등 여러 오버로드가 있을 수 있어 인자수 맞춰 호출
                // 우선 (Thing, int, bool) 시도 -> 안되면 (Thing, int)
                object ret = null;
                try
                {
                    var mi3 = ownerType.GetMethod("TryAddOrTransfer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                        null, new Type[] { typeof(Thing), typeof(int), typeof(bool) }, null);
                    if (mi3 != null)
                        ret = mi3.Invoke(ownerObj, new object[] { thing, count, true });
                    else
                    {
                        var mi2 = ownerType.GetMethod("TryAddOrTransfer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                            null, new Type[] { typeof(Thing), typeof(int) }, null);
                        if (mi2 != null)
                            ret = mi2.Invoke(ownerObj, new object[] { thing, count });
                        else
                            return false;
                    }
                }
                catch
                {
                    return false;
                }

                // ret: bool 또는 int일 수 있음
                if (ret is bool b) return b;
                if (ret is int moved) return moved > 0;

                // void면 예외 없었으니 성공 취급
                return ret == null;
            }
            catch
            {
                return false;
            }
        }
    }
}