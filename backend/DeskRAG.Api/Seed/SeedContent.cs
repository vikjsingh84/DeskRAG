using DeskRAG.Api.Rag;

namespace DeskRAG.Api.Seed;

public abstract record Block;
public sealed record Para(string Text) : Block;
public sealed record Bullets(params string[] Items) : Block;
public sealed record Steps(params string[] Items) : Block;
public sealed record Callout(string Label, string Text) : Block;
public sealed record Subheading(string Text) : Block;

/// <summary>Each section becomes one page of the document, cited by its heading.</summary>
public sealed record Section(string Heading, params Block[] Blocks);

public sealed record SeedDocument(
    string FileName, string Title, string Subtitle, string Classification, string SourceType, string AccessRole, IReadOnlyList<Section> Sections);

/// <summary>Fictional documentation for the AeroHub Pro X1 Smart Router.</summary>
public static class SeedContent
{
    public static readonly SeedDocument Manual = new(
        "AeroHub_Pro_X1_Manual",
        "AeroHub Pro X1 Smart Router - User Manual",
        "Tri-band Wi-Fi 7 router · Manual revision 3.4 (firmware v3.4)",
        "PUBLIC",
        SourceTypes.Manual, AccessRoles.Public,
        [
            new Section("1. Welcome and What's in the Box",
                new Para("Thank you for choosing the AeroHub Pro X1, a tri-band Wi-Fi 7 (802.11be) smart router with 2.4 GHz, 5 GHz and 6 GHz radios, a 2.5 Gbps WAN port, four 1 Gbps LAN ports and one USB 3.0 port."),
                new Subheading("Box contents"),
                new Bullets("AeroHub Pro X1 router", "12 V / 3 A power adapter", "1 m Cat6 Ethernet cable", "Quick Start card with the default Wi-Fi name and password"),
                new Subheading("Key specifications"),
                new Bullets("Wi-Fi 7 with 320 MHz channels on 6 GHz and Multi-Link Operation (MLO)", "Combined throughput up to 19 Gbps",
                    "Quad-core 2.0 GHz processor, 2 GB RAM", "WPA3-Personal and WPA3-Enterprise security", "Operating temperature 0-40 °C"),
                new Callout("Note", "Your default Wi-Fi name (SSID) and password are printed on the label on the bottom of the router and on the Quick Start card.")),

            new Section("2. Getting Started and Setup",
                new Subheading("Physical installation"),
                new Steps("Place the router in a central, elevated location away from metal objects and microwaves.",
                    "Connect your modem or ONT to the blue 2.5G WAN port using the supplied Ethernet cable.",
                    "Connect the power adapter and press the power button on the back. The status LED pulses white while starting (about 2 minutes)."),
                new Subheading("Setup with the AeroHub app (recommended)"),
                new Steps("Install the AeroHub app from the App Store or Google Play and create an AeroHub account.",
                    "Tap Add Device and scan the QR code on the router label.",
                    "Follow the prompts to choose your Wi-Fi name, password and admin password.",
                    "The app checks for the latest firmware and installs it automatically."),
                new Subheading("Setup with a web browser"),
                new Para("Connect a computer to the router and open http://aerohub.local or http://192.168.50.1. Sign in with the admin password printed on the router label, then follow the setup wizard. You will be asked to change the admin password on first sign-in."),
                new Callout("Tip", "Units set up through the AeroHub app have Secure Admin Lock enabled automatically from firmware v3.4.")),

            new Section("3. LED Status Codes",
                new Para("The status LED on the front of the AeroHub Pro X1 shows the router's state:"),
                new Bullets(
                    "Solid white: Connected to the internet and working normally.",
                    "Pulsing white: Starting up, or ready for setup.",
                    "Solid amber: Connected to the modem but no internet. Check your ISP connection.",
                    "Pulsing amber: Firmware update in progress. Do not unplug the router.",
                    "Flashing amber three times: Factory reset accepted.",
                    "Blinking blue: WPS pairing or AeroHub Node mesh pairing is active (up to 2 minutes).",
                    "Solid red: Hardware or firmware fault. Power cycle the router; if it stays red, use Recovery Mode or contact support.",
                    "Blinking red: The WAN cable is not connected.",
                    "Off: No power, or LED turned off in Settings > System > LED brightness."),
                new Callout("Night mode", "LED brightness can be scheduled to turn off at night in the AeroHub app under Settings > LED.")),

            new Section("4. Firmware Updates",
                new Para("AeroHub releases firmware updates with security fixes and new features. The X1 uses dual firmware banks, so a failed or interrupted update automatically falls back to the previous version."),
                new Subheading("Automatic updates"),
                new Para("Automatic updates are enabled by default. The router checks daily and installs updates during the maintenance window, 3:00-4:00 AM local time by default. You can change the window in System > Firmware > Automatic update window."),
                new Subheading("Manual update"),
                new Steps("Sign in to http://192.168.50.1 and open System > Firmware.",
                    "Click Check for updates, or click Upload to install a firmware file downloaded from support.aerohub.example.",
                    "Wait until the LED changes from pulsing amber to solid white. An update takes about 6-10 minutes. Do not unplug the router."),
                new Subheading("Firmware v3.4 highlights"),
                new Bullets("Secure Admin Lock to protect the router from tampering", "Improved MLO stability with Wi-Fi 7 phones",
                    "WPA3 transition mode for 2.4 GHz guest networks", "Security fixes")),

            new Section("5. Factory Reset",
                new Para("A factory reset erases all settings, including your Wi-Fi name, passwords and parental controls, and restores the factory defaults printed on the router label."),
                new Subheading("Standard factory reset"),
                new Steps("Make sure the router is powered on and the LED is solid or pulsing white.",
                    "Use a paperclip to press and hold the recessed Reset button on the back of the router for 10 seconds.",
                    "Release the button when the status LED flashes amber three times.",
                    "Wait about 3 minutes for the router to restart. The LED pulses white when it is ready for setup."),
                new Subheading("Reset from the app or web interface"),
                new Para("If you can still sign in, you can also reset from the AeroHub app (Settings > Advanced > Factory Reset) or from the web interface (System > Backup & Reset > Factory Reset)."),
                new Callout("Important", "Back up your configuration in System > Backup & Reset before resetting if you want to restore your settings later.")),

            new Section("6. Basic Troubleshooting",
                new Bullets(
                    "No internet (solid amber LED): restart your modem first, wait 2 minutes, then restart the router.",
                    "Slow Wi-Fi: move the router to a central location, and use the 5 GHz or 6 GHz network for nearby devices.",
                    "Cannot open 192.168.50.1: make sure your device is connected to the AeroHub network, or try http://aerohub.local.",
                    "Forgot Wi-Fi password: view or change it in the AeroHub app under Wi-Fi > Main Network.",
                    "Router does not turn on: check the adapter is 12 V / 3 A and the power button is pressed."),
                new Para("For further help, visit support.aerohub.example or contact AeroHub Support through the app. Keep your router's serial number (on the label) ready."),
                new Callout("Warranty", "See the AeroHub FAQ for warranty coverage and registration.")),
        ]);

    public static readonly SeedDocument Faq = new(
        "AeroHub_FAQs",
        "AeroHub Pro X1 - Frequently Asked Questions",
        "Answers to the most common customer questions",
        "PUBLIC",
        SourceTypes.Faq, AccessRoles.Public,
        [
            new Section("Warranty and Registration",
                new Subheading("What warranty comes with the AeroHub Pro X1?"),
                new Para("The AeroHub Pro X1 includes a 2-year limited hardware warranty from the date of purchase. It covers manufacturing defects and hardware failures under normal use. It does not cover physical damage, liquid damage, power surges, or units modified with third-party firmware."),
                new Subheading("Can I extend the warranty?"),
                new Para("Yes. Register your router in the AeroHub app within 90 days of purchase to receive a free third year of warranty coverage. AeroHub Care+ adds accidental damage protection for up to 4 years."),
                new Subheading("How do I make a warranty claim?"),
                new Para("Contact AeroHub Support with your serial number and proof of purchase. Our support team will run diagnostics with you before approving a replacement.")),

            new Section("Wi-Fi 7 Compatibility",
                new Subheading("Do I need Wi-Fi 7 devices to use the AeroHub Pro X1?"),
                new Para("No. The X1 is backward compatible with Wi-Fi 6E, Wi-Fi 6, Wi-Fi 5 and older devices. Wi-Fi 7 features such as 320 MHz channels and Multi-Link Operation (MLO) are only used by Wi-Fi 7 devices."),
                new Subheading("Which devices support Wi-Fi 7?"),
                new Para("Examples include recent flagship phones (such as Galaxy S24 and later, Pixel 9 and later, iPhone 16 and later) and laptops with Intel BE200 or Qualcomm FastConnect 7800 adapters. Check your device's specifications for 802.11be."),
                new Subheading("Why can't my device see the 6 GHz network?"),
                new Para("Only Wi-Fi 6E and Wi-Fi 7 devices can use 6 GHz, and the 6 GHz band requires WPA3 security. Older devices will connect to 2.4 GHz or 5 GHz automatically.")),

            new Section("Guest Networks",
                new Subheading("How do I set up a guest network?"),
                new Para("Open the AeroHub app and go to Wi-Fi > Guest Network, or use Guest Network in the web interface. You can create up to three guest networks, each with its own name and password."),
                new Subheading("Can guests see my devices?"),
                new Para("No. Guest networks are isolated by default: guest devices can reach the internet but cannot see your main network, printers, or other guests."),
                new Subheading("Can I share the guest Wi-Fi with a QR code?"),
                new Para("Yes. In the app, tap Share on the guest network to show a QR code that guests can scan with their phone camera. You can also set a schedule to turn the guest network off automatically.")),

            new Section("Accounts, Mesh and Other Questions",
                new Subheading("Do I need an AeroHub account?"),
                new Para("An account is required for app setup and remote management. You can manage the router locally from a browser without an account."),
                new Subheading("Can I add mesh satellites?"),
                new Para("Yes. The X1 supports up to six AeroHub Node satellites. Add them from the app with Add Device > AeroHub Node."),
                new Subheading("Does the X1 work with my ISP?"),
                new Para("The X1 works with cable, fiber and DSL providers that hand off an Ethernet connection. It supports DHCP, PPPoE, static IP and VLAN tagging for fiber providers that require it."),
                new Subheading("Does the router support VPN?"),
                new Para("Yes. The X1 includes a built-in WireGuard and OpenVPN server for secure remote access to your home network.")),
        ]);

    public static readonly SeedDocument Playbook = new(
        "Support_Escalation_Playbook",
        "Support Escalation Playbook - AeroHub Pro X1",
        "Internal troubleshooting and RMA guidance for support agents",
        "INTERNAL - SUPPORT AGENTS ONLY",
        SourceTypes.InternalPolicy, AccessRoles.SupportAgent,
        [
            new Section("Tiered Troubleshooting Flow",
                new Para("All AeroHub Pro X1 contacts follow the tiered flow below. Log every step in the case record."),
                new Bullets(
                    "Tier 1 (target resolution 15 minutes): confirm firmware version, LED status, and run the in-app Network Diagnostics. Apply manual and known-ticket fixes.",
                    "Tier 2 (target resolution 2 business days): collect a Support Bundle (Settings > System > Support Bundle) and review WAN, Wi-Fi and kernel logs.",
                    "Tier 3 / Engineering: suspected firmware defects, reproducible crashes, or three or more customers reporting the same new symptom within 7 days."),
                new Callout("Known issue", "Firmware v3.4: if the Reset button is ignored, Secure Admin Lock is active. Use the WPS + Reset power-on procedure documented in ticket TK-4092 before considering an RMA.")),

            new Section("RMA Approval Thresholds",
                new Para("Agents may approve a Return Merchandise Authorization (RMA) only when the following thresholds are met:"),
                new Bullets(
                    "Within 30 days of purchase: Tier 1 may approve an RMA immediately for any confirmed hardware fault, no Support Bundle required.",
                    "Day 31 to end of warranty: requires a Support Bundle plus at least two failed remediation steps logged in the case (for example factory reset and Recovery Mode).",
                    "Hardware error codes E-500 to E-599, or a solid red LED that persists after Recovery Mode: approve an RMA immediately at any tier.",
                    "Customers with 2 or more RMAs in the last 12 months: escalate to Tier 3 for review before approving another.",
                    "Out of warranty: offer the 30% loyalty discount on a new unit instead of an RMA."),
                new Subheading("Advance replacement"),
                new Para("AeroHub Care+ and Business customers are eligible for advance replacement: ship the new unit first, with a 14-day window to return the faulty unit.")),

            new Section("Goodwill Credits and Escalation SLAs",
                new Subheading("Goodwill credit limits"),
                new Bullets("Tier 1 agents: up to $25 store credit per case.", "Tier 2 agents: up to $75 store credit per case.",
                    "Above $75: requires Support Team Lead approval in the case record."),
                new Subheading("Escalation SLAs"),
                new Bullets("Priority 1 (complete outage, business customer): first response within 1 hour.",
                    "Priority 2 (degraded service): first response within 4 business hours.",
                    "Priority 3 (questions and configuration help): first response within 1 business day."),
                new Callout("Privacy", "Never ask customers for their Wi-Fi password or AeroHub account password. Support Bundles are automatically redacted.")),
        ]);

    public static readonly SeedDocument HrPolicy = new(
        "HR_Employee_Hardware_Policy",
        "HR Employee Hardware & Discount Policy",
        "AeroHub Inc. · People Operations · Policy HR-114",
        "CONFIDENTIAL - HR / ADMIN ONLY",
        SourceTypes.InternalPolicy, AccessRoles.HrAdmin,
        [
            new Section("Employee Purchase Program",
                new Para("Full-time and part-time employees with at least 90 days of service are eligible for the Employee Purchase Program (EPP)."),
                new Bullets(
                    "Employees receive a 40% discount on AeroHub hardware purchased through the internal EPP store.",
                    "The limit is 3 units per product line per calendar year.",
                    "Immediate family members in the same household are eligible for a 20% discount, using the employee's EPP code.",
                    "Contractors, interns and temporary staff are not eligible for the EPP.",
                    "Units purchased through the EPP may not be resold within 12 months of purchase."),
                new Callout("Tax", "The discount above 20% is reported as a taxable fringe benefit in the employee's payroll in the US.")),

            new Section("Company-Issued Hardware Replacement",
                new Bullets(
                    "Company-issued laptops are refreshed every 36 months; phones every 24 months.",
                    "Employees can request early replacement for hardware failure through the IT portal; IT verifies the fault before approval.",
                    "Lost or stolen devices must be reported to IT Security within 24 hours so the device can be remotely wiped.",
                    "The first lost device in a 24-month period is replaced at no cost. Further losses require HR Business Partner approval.",
                    "Any replacement or purchase above $500 that is outside the refresh cycle requires HR Business Partner approval."),
                new Subheading("Offboarding"),
                new Para("Departing employees must return all company-issued hardware within 5 business days of their last day. Employees may buy their laptop at its depreciated book value if it is older than 24 months.")),
        ]);

    public static IReadOnlyList<SeedDocument> AllDocuments => [Manual, Faq, Playbook, HrPolicy];

    /// <summary>Plain-text rendering of a section, in the same shape as an imported web article.</summary>
    public static string ToText(Section section)
    {
        var lines = new List<string>();
        foreach (var block in section.Blocks)
        {
            switch (block)
            {
                case Para p: lines.Add(p.Text); break;
                case Subheading h: lines.Add(""); lines.Add(h.Text); break;
                case Bullets b: lines.AddRange(b.Items.Select(i => "- " + i)); break;
                case Steps s: lines.AddRange(s.Items.Select((i, n) => $"{n + 1}. {i}")); break;
                case Callout c: lines.Add($"{c.Label}: {c.Text}"); break;
            }
        }
        return string.Join('\n', lines).Trim();
    }
}
