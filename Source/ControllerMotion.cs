using UnityEngine;

internal static class ControllerMotion
{
    private const float DeadzoneMeters = 0.004f;

    internal static Vector3 Consume(ref Vector3 anchor, Vector3 position)
    {
        var displacement = position - anchor;
        var distance = displacement.magnitude;
        if (distance <= DeadzoneMeters)
            return Vector3.zero;

        var movement = displacement * ((distance - DeadzoneMeters) / distance);
        anchor += movement;
        return movement;
    }

    internal static float WheelMovement(Vector3 handPosition, Vector3 movement, float rotationSign)
    {
        var radius = Mathf.Sqrt(handPosition.x * handPosition.x + handPosition.z * handPosition.z);
        if (radius < 0.02f)
            return 0f;
        return (handPosition.z * movement.x - handPosition.x * movement.z) / radius * rotationSign;
    }
}
