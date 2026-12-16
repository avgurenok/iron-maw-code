using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Texts of the paper sheets lying along trash trails: old Carrier logs, Institute forms, glitched lines, symbol rows.
    /// Printable ASCII only (the paper font), each within PaperSheetArt note limits (200 chars, 12 wrapped lines of 20).
    /// The sheet carries the English text (the key); PaperSheetArt.DrawNote translates it per client via ru.txt.
    /// Editing a note here orphans its ru row.
    /// </summary>
    [NoAutoStaticsCleanup] // immutable lookup table
    public static class LandmarkNotes
    {
        private static readonly string[] All =
        {
            "CARRIER 07 / LEG 3\nSTOPPED FOR WOOD.\nPELL DID NOT COME BACK.\nDEPARTED ON SCHEDULE.",
            "CARRIER 12 / LOG\nBOILER HOLDING.\nTHE CREW IS QUIET.\nNOBODY ASKS WHERE THE\nOTHERS WENT.",
            "CARRIER 04 / LEG 9\nWE LEFT THE TRACK TO\nLOOK. THE SNOW CLOSED\nBEHIND US LIKE A DOOR.\nTHE TRAIN WAITED. IT\nALWAYS WAITS.",
            "CARRIER 21 / LEG 2\nFOUND A BOOT, LEFT.\nTOOK IT. IT WAS\nWORTH $3.\nWHOSE FOOT WAS IT?",
            "CARRIER 09 / LEG 5\nCREW COMPLEMENT 4 OF 4.\nCREW COMPLEMENT 3 OF 4.\nCREW COMPLEMENT 4 OF 4.\nI DO NOT REMEMBER THE\nSECOND ONE.",
            "CARRIER 02 / LEG 6\nHEARD SOMEONE CALL MY\nNAME FROM THE TREES.\nIT WAS MY VOICE.\nI KEPT WALKING.",
            "CARRIER 15 / LOG\nDAY 11. THE SKY IS THE\nSAME COLOR AS THE\nGROUND. WE SLEEP IN\nSHIFTS. NOBODY\nSLEEPS.",
            "CARRIER 18 / LEG 4\nDEPOSITED 12 ITEMS.\nPAID $9.\nTHE MACHINE THANKED US.\nIT SOUNDED SINCERE.",
            "CARRIER 05 / LEG 7\nTHE WALL AT REPOSITORY\n031 HAS A SHAPE IN IT.\nI THINK IT IS MY\nGLOVE.",
            "CARRIER 11 / LEG 1\nFIRST SHIFT. EVERYONE\nIS KIND. THE STATION\nSMELLS OF COLD COFFEE\nAND THERE IS NO\nCOFFEE.",
            "INSTITUTE FOR HUMAN\nCONTINUITY\nNOTICE OF TRANSFER\nDEAR [CONTRIBUTOR_NAME]\nYOUR SUPERVISOR WILL\nCONTACT YOU.\nSUPERVISOR: [VACANT]",
            "FORM 14-B\nREQUEST FOR LEAVE\nAPPROVED BY: [VACANT]\nRETURN DATE: NOT\nSCHEDULED\nTHANK YOU FOR YOUR\nCONTRIBUTION.",
            "STRATUM PROJECT\nREPOSITORY 019\nPOPULATION STATUS:\nUNCONFIRMED\nFORWARDED TO DEPARTMENT\nOF PUBLIC RELATIONS\n(STATUS: DISSOLVED)",
            "THIS MESSAGE HAS\n0 CONFIRMED RECIPIENTS.\nIF YOU ARE READING IT,\nPLEASE DISREGARD THE\nABOVE.",
            "RECEIPT 00418 822 117\nITEM: GLOVE, SINGLE\nCONDITION: WORN\nPRIOR OWNER: [UNKNOWN]\nSTATUS: DEPOSITED\nEVERY OBJECT MATTERS.",
            "NOTICE\nREPOSITORIES BEHIND\nTHE CARRIER HAVE BEEN\nSEALED. PLEASE DO NOT\nATTEMPT TO RETURN.",
            "INSTITUTE FOR HUMAN\nCONTINUITY\nSURVEY: HOW WAS YOUR\nSHIFT?\n[ ] GOOD\n[ ] ADEQUATE\n[ ] I WAS NOT THERE",
            "RETURN OF POPULATION:\nNOT SCHEDULED\nNEXT CREW:\n[NONE SCHEDULED]\nTHE LAYER THANKS YOU.",
            "THEY ARE STILL AT THE\nTABLES. THEY ARE\nSTILL AT THE TABLES.\nTHEY ARE STILL AT THE\nTABLES. THE TABLES\nARE EMPTY.",
            "I WAS HERE.\nI WAS HERE.\nI WAS HERE. WAS I\nHERE. THE WALL\nREMEMBERS THE HAND\nNOT THE MAN.",
            "COUNT THE\nCONTRIBUTORS: 4\nCOUNT AGAIN: 5\nCOUNT AGAIN: 4\nDO NOT COUNT AGAIN.",
            "# # # # # # # # # #\n# . # . # . # . # .\n# # # # # # # # # #\n. # . # . # . # . #\n# # # # # # # # # #",
            "+ - - + - - + - - +\n| o |   | o |   |\n+ - - + - - + - - +\n|   | o |   | o |\n+ - - + - - + - - +",
            "^ ^ ^ ^ ^ ^ ^ ^ ^ ^\n^ ^ ^ ^ ^ ^ ^ ^ ^\n^ ^ ^ ^ ^ ^ ^ ^ ^ ^\nIT IS CLOSER NOW\n^ ^ ^ ^ ^ ^ ^ ^ ^",
            "N0 SIGNAL FR0M\nREP0SITORY 000.\nREP0SITORY 000 D0ES\nN0T EXIST.\nPLEASE PR0CEED T0\nREP0SITORY 000.",
        };

        public static int Count => All.Length;

        public static string Pick(DeterministicRNG rng) => All[rng.Range(0, All.Length)];

        public static string Get(int index) => All[index];
    }
}
