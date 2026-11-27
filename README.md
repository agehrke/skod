# skod

A command-line tool for booking classes at Kurhotel Skodsborg (skodsborg.try.be), so you don't need the website. See [API.md](API.md) for how the site works under the hood.

## Setup
Requires the .NET 10 SDK. Put your login in `.env` in this folder, or in environment variables:
```
TRYBE_EMAIL=you@example.com
TRYBE_PASSWORD=...
```
Build:
```
dotnet build src/Skod
```
Or publish a single exe and put it on your PATH:
```
dotnet publish src/Skod -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```
If you use the published exe from another folder, set the environment variables, because it won't find the `.env` file in this folder.

## Usage
```
skod list                     # the next 7 days
skod list tue cross           # Tuesday, classes or instructors matching "cross"
skod list --days 14 --free    # only classes with free spots
skod book tue 7 cross         # book (joins the waitlist if the class is full)
skod book 087876              # book by the id shown in 'list'
skod bookings                 # upcoming bookings, with duplicates flagged
skod cancel 0089db            # cancel by the id shown in 'bookings'
skod whoami | logout | help
```
Booking and cancelling ask for confirmation. Pass `-y` to skip it. `-v` logs the HTTP requests.
