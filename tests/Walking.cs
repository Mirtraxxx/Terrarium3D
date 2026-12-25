using System;
using Microsoft.Xna.Framework;
using Terraria;

namespace Terrarium3D.Tests;

internal static class Walking
{
    // One frame of walking along the world's own axes, whichever way the body looks.
    public static void Walk(this Player3D body, float dt, float moveX, float moveZ, bool jump, bool sprint, bool dropThrough = false,
        Player local = null, Vector3 dashWish = default)
    {
        float yaw = body.Yaw;
        body.Yaw = moveX == 0f && moveZ == 0f ? body.FacingYaw : 0f; // at yaw 0 forward is -Z and right is +X
        body.Update(dt, -moveZ, moveX, jump, sprint, dropThrough, local, dashWish);
        body.Yaw = yaw;
    }
}
