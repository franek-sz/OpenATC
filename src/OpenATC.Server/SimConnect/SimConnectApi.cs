using System.Runtime.InteropServices;

namespace OpenATC.Server.SimConnect;

/// <summary>
/// The few native SimConnect.dll functions OpenATC needs, loaded at runtime.
/// Building therefore needs no MSFS SDK, and the DLL location can be configured.
/// </summary>
internal sealed class SimConnectApi
{
    public const int EFail = unchecked((int)0x80004005);
    public const uint ObjectIdUser = 0;
    public const uint PeriodSecond = 4;
    public const uint RequestFlagTagged = 2;
    public const uint DatatypeFloat64 = 4;
    public const uint DatatypeString128 = 8;
    public const uint DatatypeString256 = 9;
    public const uint SimObjectTypeAircraft = 2;
    public const uint FacilityListAirport = 0;

    public const uint RecvException = 1;
    public const uint RecvOpen = 2;
    public const uint RecvQuit = 3;
    public const uint RecvSimObjectData = 8;
    public const uint RecvSimObjectDataByType = 9;
    public const uint RecvAirportList = 18;
    // The published enum lists one more entry than the SDK header; these are the header's values.
    public const uint RecvFacilityData = 28;
    public const uint RecvFacilityDataEnd = 29;

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    public delegate int OpenFn(out nint handle, string name, nint window, uint userEvent, nint eventHandle, uint configIndex);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int CloseFn(nint handle);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    public delegate int AddToDataDefinitionFn(nint handle, uint defineId, string datumName, string? unitsName, uint datumType, float epsilon, uint datumId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int RequestDataOnSimObjectFn(nint handle, uint requestId, uint defineId, uint objectId, uint period, uint flags, uint origin, uint interval, uint limit);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int GetNextDispatchFn(nint handle, out nint data, out uint size);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int GetLastSentPacketIdFn(nint handle, out uint packetId);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int RequestDataOnSimObjectTypeFn(nint handle, uint requestId, uint defineId, uint radiusMeters, uint type);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    public delegate int AddToFacilityDefinitionFn(nint handle, uint defineId, string fieldName);

    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    public delegate int RequestFacilityDataFn(nint handle, uint defineId, uint requestId, string icao, string region);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    public delegate int RequestFacilitiesListFn(nint handle, uint type, uint requestId);

    public string Path { get; }
    public OpenFn Open { get; }
    public CloseFn Close { get; }
    public AddToDataDefinitionFn AddToDataDefinition { get; }
    public RequestDataOnSimObjectFn RequestDataOnSimObject { get; }
    public GetNextDispatchFn GetNextDispatch { get; }
    public GetLastSentPacketIdFn GetLastSentPacketId { get; }
    public RequestDataOnSimObjectTypeFn RequestDataOnSimObjectType { get; }
    public AddToFacilityDefinitionFn AddToFacilityDefinition { get; }
    public RequestFacilityDataFn RequestFacilityData { get; }
    public RequestFacilitiesListFn RequestFacilitiesList { get; }

    private SimConnectApi(string path)
    {
        var library = NativeLibrary.Load(path);
        Path = path;
        Open = Bind<OpenFn>("SimConnect_Open");
        Close = Bind<CloseFn>("SimConnect_Close");
        AddToDataDefinition = Bind<AddToDataDefinitionFn>("SimConnect_AddToDataDefinition");
        RequestDataOnSimObject = Bind<RequestDataOnSimObjectFn>("SimConnect_RequestDataOnSimObject");
        GetNextDispatch = Bind<GetNextDispatchFn>("SimConnect_GetNextDispatch");
        GetLastSentPacketId = Bind<GetLastSentPacketIdFn>("SimConnect_GetLastSentPacketID");
        RequestDataOnSimObjectType = Bind<RequestDataOnSimObjectTypeFn>("SimConnect_RequestDataOnSimObjectType");
        AddToFacilityDefinition = Bind<AddToFacilityDefinitionFn>("SimConnect_AddToFacilityDefinition");
        RequestFacilityData = Bind<RequestFacilityDataFn>("SimConnect_RequestFacilityData");
        RequestFacilitiesList = Bind<RequestFacilitiesListFn>("SimConnect_RequestFacilitiesList");

        T Bind<T>(string export) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, export));
    }

    /// <summary>Loads the configured DLL, or the first one found in the usual SDK locations.</summary>
    public static SimConnectApi Load(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            var full = System.IO.Path.GetFullPath(Environment.ExpandEnvironmentVariables(configuredPath));
            return File.Exists(full)
                ? new SimConnectApi(full)
                : throw new DllNotFoundException($"SimConnectDllPath points to a file that does not exist: {full}");
        }

        var found = Candidates().FirstOrDefault(File.Exists) ?? throw new DllNotFoundException(
            "SimConnect.dll was not found. Install the MSFS 2024 SDK, or set SimConnectDllPath in config/openatc.json.");
        return new SimConnectApi(found);
    }

    private static IEnumerable<string> Candidates()
    {
        yield return System.IO.Path.Combine(AppContext.BaseDirectory, "SimConnect.dll");

        // Machine-level values are read too: a terminal opened before the SDK install has a stale environment.
        string?[] roots =
        [
            Environment.GetEnvironmentVariable("MSFS2024_SDK"),
            Environment.GetEnvironmentVariable("MSFS2024_SDK", EnvironmentVariableTarget.Machine),
            @"C:\MSFS 2024 SDK",
            Environment.GetEnvironmentVariable("MSFS_SDK"),
            Environment.GetEnvironmentVariable("MSFS_SDK", EnvironmentVariableTarget.Machine),
            @"C:\MSFS SDK",
        ];
        foreach (var root in roots)
            if (!string.IsNullOrWhiteSpace(root))
                yield return System.IO.Path.Combine(root, "SimConnect SDK", "lib", "SimConnect.dll");
    }
}
