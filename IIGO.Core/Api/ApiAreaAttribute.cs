using IIGO.Services;

namespace IIGO.Api
{
    /// <summary>
    /// The <see cref="ApiScopes"/> area a controller or action belongs to. GET requests need read access to it
    /// and other methods need write access, unless the action has <see cref="ApiAccessLevelAttribute"/>.
    /// Endpoints without an area need a full-access key.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, Inherited = true)]
    public class ApiAreaAttribute(string area) : Attribute
    {
        public string Area { get; } = area;
    }

    /// <summary>
    /// The access level an action needs, in place of the default from its HTTP method. Use
    /// <see cref="ApiAccess.Operate"/> for actions such as start, stop and recycle that don't create, change or delete anything.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public class ApiAccessLevelAttribute(ApiAccess access) : Attribute
    {
        public ApiAccess Access { get; } = access;
    }

    /// <summary>
    /// Marks an action that only a full-access key may call, whatever access the key has to the controller's area.
    /// For actions that amount to administrator rights, such as saving a scheduled task, which can run any program as SYSTEM.
    /// </summary>
    [AttributeUsage(AttributeTargets.Method)]
    public class ApiFullAccessAttribute : Attribute
    {
    }
}
