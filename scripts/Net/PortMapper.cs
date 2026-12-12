using System.Threading.Tasks;
using Godot;

namespace Chernobog.Net;

/// <summary>
/// Opens the game port on the home router with UPnP while hosting, and closes
/// it again when hosting stops. Discovery can take a few seconds, so it runs
/// on a background task and reports back on the main thread.
/// </summary>
public partial class PortMapper : RefCounted
{
	public enum State { Idle, Working, Open, Failed }

	private const string Description = "Chernobog";
	/// <summary>Lease in seconds, so a crash can't leave the port open for good.</summary>
	private const int LeaseSeconds = 4 * 60 * 60;

	[Signal] public delegate void FinishedEventHandler();

	public State Status { get; private set; } = State.Idle;
	public string PublicAddress { get; private set; } = "";
	public string Message { get; private set; } = "";

	private Upnp _upnp;
	private int _port;
	private int _generation;

	public void Open(int port)
	{
		_port = port;
		Status = State.Working;
		Message = "Opening port on your router…";
		int gen = ++_generation;
		Task.Run(() => OpenBlocking(port, gen));
	}

	private void OpenBlocking(int port, int gen)
	{
		var upnp = new Upnp();
		State status;
		string message;
		string address = "";
		int err = upnp.Discover(2000, 2, "InternetGatewayDevice");
		if (err != (int)Upnp.UpnpResult.Success || upnp.GetGateway() == null || !upnp.GetGateway().IsValidGateway())
		{
			status = State.Failed;
			message = "No UPnP router found. Forward UDP " + port + " by hand, or use Tailscale.";
		}
		else
		{
			err = upnp.AddPortMapping(port, port, Description, "UDP", LeaseSeconds);
			if (err == (int)Upnp.UpnpResult.OnlyPermanentLeaseSupported)
				err = upnp.AddPortMapping(port, port, Description, "UDP", 0);
			if (err != (int)Upnp.UpnpResult.Success)
			{
				status = State.Failed;
				message = $"Router refused to open UDP {port} (UPnP error {err}). Forward it by hand, or use Tailscale.";
			}
			else
			{
				status = State.Open;
				address = upnp.QueryExternalAddress();
				message = $"UDP {port} is open on your router.";
				if (IsPrivateOrCgnat(address))
					message += " Your router's outside address is private (carrier-grade NAT), so friends outside probably can't reach it. Use Tailscale.";
			}
		}
		Callable.From(() => Finish(gen, upnp, status, message, address)).CallDeferred();
	}

	private void Finish(int gen, Upnp upnp, State status, string message, string address)
	{
		if (gen != _generation)
		{
			// Hosting stopped while we were working: undo the mapping we just made.
			if (status == State.Open)
				upnp.DeletePortMapping(_port, "UDP");
			return;
		}
		_upnp = status == State.Open ? upnp : null;
		Status = status;
		Message = message;
		PublicAddress = address;
		EmitSignal(SignalName.Finished);
	}

	/// <summary>Removes the mapping. Blocks briefly; call it when hosting ends.</summary>
	public void Close()
	{
		_generation++;
		if (_upnp != null)
		{
			_upnp.DeletePortMapping(_port, "UDP");
			_upnp = null;
		}
		Status = State.Idle;
		Message = "";
		PublicAddress = "";
	}

	public static bool IsPrivateOrCgnat(string ip)
	{
		var parts = ip.Split('.');
		if (parts.Length != 4 || !int.TryParse(parts[0], out int a) || !int.TryParse(parts[1], out int b))
			return false;
		return a == 10 || (a == 172 && b >= 16 && b <= 31) || (a == 192 && b == 168)
			|| (a == 100 && b >= 64 && b <= 127);
	}
}
